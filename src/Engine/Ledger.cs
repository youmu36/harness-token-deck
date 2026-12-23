using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Globalization;
using Deck.Sources;
using static Deck.Rules;

namespace Deck;

public record Source(string Name, string Root = "", long Since = 0, bool Visible = true, bool Paused = true, bool Reviewed = false,
    string? Version = null, string Status = "未启用", bool Behind = true, long Revision = 0, bool AutoGroup = false, string? GroupNotice = null, long CheckedAt = 0, string? BalanceProvider = null, string[]? ManualGroups = null);
public record ScanMetrics(bool Full,int Files,int Parsed,long Bytes,long DiscoveryMs,bool Behind);
public record Preferences(int Offset = 480, bool Dark = false, bool Countdown = true, bool Tray = true, bool Startup = false, int Interval = 2);
public sealed partial class Ledger : IDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static string Pack<T>(T item) => JsonSerializer.Serialize(item, Json);
    internal static T Unpack<T>(object? value) => JsonSerializer.Deserialize<T>((string)value!, Json) ?? throw new InvalidDataException();
    internal static string Id() => Guid.NewGuid().ToString("N");
    static Ledger() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());
    readonly SqliteConnection db;
    readonly FileStream lease;
    readonly FileStream? externalLease;
    public string DatabaseFolder {get;}
    public bool Fresh {get;}
    readonly Dictionary<string,string> oldSpellings=[];
    readonly TimeProvider time;
    readonly object gate = new();
    readonly string home;
    SqliteTransaction? tx;
    public long Now => time.GetUtcNow().ToUnixTimeMilliseconds();
    public Ledger(string folder, TimeProvider? clock = null,Func<string,string>? unlock=null)
    {
        unlockKey=unlock;
        home = Path.GetFullPath(folder); Directory.CreateDirectory(home);
        lease = LockDatabase(home);
        time = clock ?? TimeProvider.System;
        try
        {
            var pointer=Path.Combine(home,"database.path");
            DatabaseFolder=File.Exists(pointer)?LocalPath(File.ReadAllText(pointer)):home;
            if(!DatabaseFolder.Equals(home,StringComparison.OrdinalIgnoreCase))
            {
                Require(File.Exists(Path.Combine(DatabaseFolder,"deck.sqlite")),"数据库目录不可用");
                externalLease=LockDatabase(DatabaseFolder);
            }
            db=new(new SqliteConnectionStringBuilder {DataSource=Path.Combine(DatabaseFolder,"deck.sqlite"),Pooling=false}.ToString());
            db.Open();
            var version = (long)One("PRAGMA user_version")!;
            Require(version is 101 or 102 or 103 or 104 or 105 or 106 or 107 or 108 or 109 || version == 0 && (long)One("SELECT count(*) FROM sqlite_master")! == 0, "不支持的库格式");
            Fresh=version==0;
            if(version!=0)
            {
                CheckSchema(db,version);
                Require(One("PRAGMA quick_check") as string=="ok" && One("PRAGMA foreign_key_check")==null,"账本一致性检查失败");
                if(version<109)SaveRollback(version);
            }
            Run("PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;");
            if (version == 0) Write(() =>
            {
                Run(BaseSchema);
                foreach (var s in Rules.Sources) Put(s, new Source(s));
                Put("settings", new Preferences());
                foreach (var g in new[] { "待分组", "OpenAI", "Anthropic", "DeepSeek", "Google", "xAI" }) Run("INSERT INTO categories VALUES($0,(SELECT count(*) FROM categories))", g);
            });
            if (version < 102) Write(() =>
            {
                if (version == 101) MigrateBuckets();
                Run(Upgrade102);
            });
            if (version < 103) Write(MigrateGroups);
            if (version < 104) Write(MigrateReports);
            if (version < 105) Write(MigrateWallets);
            if (version < 106) Write(MigrateDiscovery);
            if (version < 107) Write(()=>Migrate107(version));
            if (version < 108) Write(Migrate108);
            if (version < 109) Write(Migrate109);
            if(One("SELECT v FROM config WHERE k='model-spellings'") is string names)
                oldSpellings=Unpack<Dictionary<string,string>>(names);
            if(All.Any(s=>s.AutoGroup))Write(InvalidateMatches);
            // A pending import is resumable. An unconfirmed file selection has no live owner after restart.
            if(ImportDraft() is {} abandoned)Write(()=>ClearImportDraft(abandoned));
        }
        catch { Dispose(); throw; }
    }
    public void Dispose() { lock (gate) { foreach(var watch in discovery.Values)watch.Dispose(); discovery.Clear(); matchers=null; db?.Dispose(); externalLease?.Dispose(); lease.Dispose(); } }
    internal SqliteCommand Cmd(string sql, params object?[] args)
    {
        var cmd = db.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = sql;
        for (int i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue("$" + i, args[i] ?? DBNull.Value);
        return cmd;
    }
    internal int Run(string sql, params object?[] args) { using var cmd = Cmd(sql, args); return cmd.ExecuteNonQuery(); }
    internal object? One(string sql, params object?[] args) { using var cmd = Cmd(sql, args); var v = cmd.ExecuteScalar(); return v is DBNull ? null : v; }
    internal List<object?[]> Rows(string sql, params object?[] args)
    {
        return StreamRows(sql,default,args).ToList();
    }
    IEnumerable<object?[]> StreamRows(string sql, CancellationToken cancel, params object?[] args)
    {
        cancel.ThrowIfCancellationRequested();
        using var cmd=Cmd(sql,args);
        using var reader=cmd.ExecuteReader();
        while(reader.Read())
        {
            cancel.ThrowIfCancellationRequested();
            var row=new object?[reader.FieldCount];
            for(int i=0;i<row.Length;i++) if(!reader.IsDBNull(i)) row[i]=reader.GetValue(i);
            yield return row;
        }
    }
    public event Action? ScheduleChanged;
    void Write(Action action,bool schedule=false)
    {
        lock (gate)
        {
            using var t = db.BeginTransaction(); tx = t;
            try { action(); t.Commit(); } finally { tx = null; }
        }
        if(schedule)ScheduleChanged?.Invoke();
    }
    void Put<T>(string key, T item) => Run("INSERT OR REPLACE INTO config VALUES($0,$1)", key, Pack(item));
    T Config<T>(string key) => Unpack<T>(One("SELECT v FROM config WHERE k=$0", key));
    public Preferences Settings { get { lock (gate) return Config<Preferences>("settings"); } }
    public Source Get(string source) { lock (gate) { Require(Rules.Sources.Contains(source)); return Config<Source>(source); } }
    public Source[] All { get { lock (gate) return Rules.Sources.Select(Get).ToArray(); } }
    public void Save(Preferences p) => Write(() =>
    {
        Require(p.Offset is >= -720 and <= 840 && p.Interval is >= 1 and <= 5);
        if (Settings.Offset != p.Offset)
        {
            if (One("SELECT 1 FROM config WHERE k LIKE 'zone:%' LIMIT 1") == null) Put("zone:0", Settings.Offset);
            Put("zone:" + Now, p.Offset);
        }
        Put("settings", p);
    },schedule:true);
    public void Configure(string source, string root, bool visible, bool paused, bool review = false) => Write(() =>
    {
        var s = Get(source);
        if (root != "")
        {
            Require(Path.IsPathFullyQualified(root) && !root.StartsWith(@"\\"), "请选择本机绝对路径");
            root = LocalPath(root);
            if (review) root = LocalPath(Locations.ReviewRoot(source,root));
            Require(!Under(root, home) && !Under(home, root) && !Under(root,DatabaseFolder) && !Under(DatabaseFolder,root), "日志与账本目录必须分开");
        }
        bool change = !root.Equals(s.Root, StringComparison.OrdinalIgnoreCase);
        if (!s.Reviewed && !review) Require(!change && paused, "请复核来源");
        if (change || review)
        {
            Require(review && (Directory.Exists(root) || Locations.Waiting(source,root) || source == "Zcode" && File.Exists(root)), "请先复核来源路径");
            Require(Locations.Waiting(source,root) || !File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint), "不支持链接目录");
            if(source=="Zcode")
            {
                try { _=Zcode.Freeze(Directory.Exists(root)?Path.Combine(root,"db.sqlite"):root); }
                catch { throw new InvalidDataException("无法读取 Zcode 用量表，请检查所选的 db.sqlite"); }
            }
            if (change)
            {
                Run("DELETE FROM config WHERE k LIKE $0","confirmed-key:"+source+":%");
                Run("DELETE FROM file_stamps WHERE source=$0",source);
                Run("DELETE FROM config WHERE k=$0","first-models:"+source);
                if(ImportDraft() is {} draft && draft.Source.Name==source)ClearImportDraft(draft);
                Run("DELETE FROM config WHERE k IN ($0,$1)",RouteKey(source),"group-modes:"+source);
                if(s.AutoGroup)
                {
                    SelectVersion(s with {AutoGroup=false,ManualGroups=[],GroupNotice=null},null,Now);
                    s=Get(source);
                }
                Run("DELETE FROM checkpoints WHERE source=$0", source);
                RemoveImport(source);
            }
            s = s with { Root = root, Reviewed = true, Since = change ? Now : s.Since, Behind = true, AutoGroup = !change && s.AutoGroup, CheckedAt=change?0:s.CheckedAt };
        }
        Require(paused || s.Reviewed, "请先复核来源");
        if((change || paused) && discovery.Remove(source,out var watch))watch.Dispose();
        if(change || paused){ReleaseMonitor(source);ReleaseMatcher(source);matchRevision++;}
        if(change)ClearAssignments(source,[]);
        if(paused && s.AutoGroup)
        {
            ResetEvidence(s);
            ModeChanged(s,false);
            SelectVersion(s with {CheckedAt=0,AutoGroup=false,ManualGroups=[],GroupNotice=null},null,Now);
            s=Get(source);
        }
        Put(source, s with { Visible = visible, Paused = paused, Status = root == "" ? "未启用" : paused ? "已暂停" : s.Paused || change ? "待采集" : s.Status });
    });
    static bool Under(string path, string parent) => path.Equals(parent, StringComparison.OrdinalIgnoreCase) || path.StartsWith(Path.TrimEndingDirectorySeparator(parent) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    public event Action? Committed;
    long settlementRevision;
    public long SettlementRevision=>Interlocked.Read(ref settlementRevision);
    public event Action<string,string>? SessionStarted;
    public event Action<string>? AccountStarted;
    public event Action? ActivityChanged;
    readonly object collection = new();
    readonly Dictionary<string,Discovery> discovery=[];
    readonly Dictionary<string,ScanMetrics> metrics=[];
    public ScanMetrics? LastScan(string source){lock(gate)return metrics.GetValueOrDefault(source);}
    public string Scan(CancellationToken cancel=default)=>Scan(false,cancel);
    public string Scan(bool manual,CancellationToken cancel=default)
    {
        if(!System.Threading.Monitor.TryEnter(collection))return "更新中";
        try {return Collect(manual,cancel);}
        finally {System.Threading.Monitor.Exit(collection);}
    }
    sealed record FileStamp(string? Identity,long Modified,long ObservedLength=-1);
    void StoreStamp(string source,string path,FileStamp stamp)=>
        Run("INSERT OR REPLACE INTO file_stamps VALUES($0,$1,$2,$3,$4)",source,path,stamp.Identity,stamp.Modified,stamp.ObservedLength);

    Discovery Watch(Source s)
    {
        var roots=FileDiscovery.Roots(s.Name,s.Root);
        lock(gate)
        {
            Require(Get(s.Name) is {Paused:false} current && current.Root==s.Root && current.Since==s.Since);
            if(discovery.TryGetValue(s.Name,out var existing))
            {
                if(existing.Valid(roots))return existing;
                existing.Dispose();
            }
            return discovery[s.Name]=new(s.Name,s.Root,roots);
        }
    }
    // Keep the file index on disk. No parser JSON is read until a stamp actually changed.
    void FilterFiles(string source,List<Boundary> files,CancellationToken cancel)
    {
        if(files.Count==0 || source=="Zcode")return;
        lock(gate)
        {
            using var cmd=Cmd("SELECT 1 FROM file_stamps WHERE source=$0 AND path=$1 AND identity=$2 AND modified=$3 AND length=$4",source,"","",0L,0L);
            cmd.Prepare();
            files.RemoveAll(file=>
            {
                cancel.ThrowIfCancellationRequested();
                cmd.Parameters[1].Value=file.Path;
                cmd.Parameters[2].Value=file.Identity;
                cmd.Parameters[3].Value=file.Modified;
                cmd.Parameters[4].Value=file.Length;
                return cmd.ExecuteScalar()!=null;
            });
        }
    }
    // The successful observation boundary is per running collector. Do not rewrite the database
    // for an unchanged configuration. After restart no gap is treated as a verified interval.
    long? lastCompact;
    string Collect(bool manual,CancellationToken cancel)
    {
        lock(gate)ExpireMonitors(Now);
        int count=0,failures=0;
        bool behind=false,activityChanged=false;
        HashSet<(string Provider,string Group)> started=[];
        var enabled=All.Where(s=>s.Reviewed && !s.Paused).ToArray();
        foreach(var source in enabled)
        {
            cancel.ThrowIfCancellationRequested();
            Discovery? watch=null;
            try
            {
                MatchRound? round=null;
                var timer=System.Diagnostics.Stopwatch.StartNew();
                if(source.Name!="Zcode")watch=Watch(source);
                var (observed,full)=watch?.Drain(manual,Now,cancel)??(FileDiscovery.Enumerate(source.Name,source.Root,cancel),true);
                string? previous;
                bool seed;
                lock(gate)
                {
                    previous=One("SELECT v FROM config WHERE k=$0","rotation:"+source.Name) is string last?Unpack<string>(last):null;
                    seed=full && One("SELECT v FROM config WHERE k=$0","first-models:"+source.Name) is string data &&
                        Unpack<long>(data)==source.Since;
                }
                // The first-run snapshot and import plans must see every boundary. Routine verification
                // can discard unchanged stamps in chunks before sorting, without monopolizing the ledger.
                if(seed)
                {
                    var snapshot=observed.ToList();
                    SeedModels(source,snapshot,cancel);
                    observed=snapshot;
                }
                if(source.Name=="Codex" && full)observed=CheckCodexTiming(source,observed,cancel);
                var examined=0;
                var files=new List<Boundary>();
                const int capacity=4096;
                bool more=false;
                var comparer=StringComparer.OrdinalIgnoreCase;
                foreach(var chunk in observed.Chunk(256))
                {
                    examined+=chunk.Length;
                    var changed=chunk.ToList();
                    FilterFiles(source.Name,changed,cancel);
                    files.AddRange(changed);
                    if(files.Count<=capacity)continue;
                    // Keep a cyclic path window after the last committed path when hints overflow.
                    // The persisted rotation also works when that file was truncated or removed.
                    more=true;
                    files=files.OrderBy(f=>comparer.Compare(f.Path,previous)<=0)
                        .ThenBy(f=>f.Path,comparer).Take(capacity).ToList();
                }
                if(more)watch?.Recheck();
                else files.Sort((a,b)=>b.Modified.CompareTo(a.Modified));
                timer.Stop();
                int changes=0,bad=0,reads=0;
                long bytes=0;
                var start=more || previous==null?0:files.FindIndex(f=>comparer.Equals(f.Path,previous))+1;
                string? processed=null;
                if(source.AutoGroup && BeginRound(source) is {} active)
                {
                    round=active;
                    if(source.CheckedAt==0 || active.Changed && active.Owner.Sessions.Count==0 || active.Owner.Sessions.Values.Any(x=>x.Tag=="" && Now-x.Last<480000))
                        ResolveGroup(source,active);
                    else lock(gate)active.Owner.Observed=active.At;
                    ReviewActive(source,active);
                }
                for(int i=0;i<files.Count;i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    var file=files[(start+i)%files.Count];
                    if(reads>=32 || changes>=1000){more=true;watch?.Retain(file.Path);continue;}
                    reads++;
                    Cursor c;
                    lock(gate)c=One("SELECT data FROM checkpoints WHERE source=$0 AND path=$1",source.Name,file.Path) is string json?Unpack<Cursor>(json):new();
                    var batch=Reader.Read(source.Name,file,c,cancel,Now);
                    more|=batch.More;bad+=batch.Invalid;bytes+=batch.Bytes;
                    var added=Commit(source,file.Path,batch,false,null,startedInRound:started,round:round);
                    if(batch.More)watch?.Retain(file.Path);
                    processed=file.Path;
                    if(changes==0 && added>0)Committed?.Invoke();
                    changes+=added;
                }
                if(more && processed!=null && files.Count>1)Write(()=>Put("rotation:"+source.Name,processed));
                count+=changes;behind|=more;
                activityChanged|=changes!=0 || source.Behind!=more;
                lock(gate) metrics[source.Name]=new(full,examined,reads,bytes,timer.ElapsedMilliseconds,more);
                Mark(source,more,Locations.Waiting(source.Name,source.Root) && examined==0 ? "等待首次对话" : (more?"有积压":changes==0?"无新增":$"新增 {changes} 笔")+(bad>0?$" · 跳过 {bad} 条":""));
            }
            catch(OperationCanceledException){watch?.Recheck();throw;}
            catch(Exception e)
            {
                lock(gate)if(discovery.Remove(source.Name,out var stale))stale.Dispose();
                failures++; Mark(source,true,e is IOException or UnauthorizedAccessException?"无法读取来源":"入账失败");
            }
        }
        foreach(var provider in started.Select(x=>x.Provider).Distinct())AccountStarted?.Invoke(provider);
        foreach(var item in started)SessionStarted?.Invoke(item.Provider,item.Group);
        if(activityChanged)ActivityChanged?.Invoke();
        bool settled=false;
        if(enabled.Length>0)Write(()=>settled=Settle());
        if(settled)Interlocked.Increment(ref settlementRevision);
        var day=Local(Now,Settings.Offset).Date.Ticks;
        var slot=Now/600000;
        if(lastSummary!=slot || lastCompact!=day && !behind && failures==0 || summaryBacklog)
        {
            Summarize(cancel,failures==0 && !behind,background:true);
            lastSummary=slot;
        }
        if(lastCompact!=day && !behind && failures==0 && !summaryBacklog)
        {
            Compact();
            lastCompact=day;
        }
        return failures>0?$"{failures} 个来源失败":behind?"仍有积压":count>0?$"新增 {count} 笔":"无新增";
    }
    void Mark(Source old,bool behind,string status)
    {
        if(old.Status==status && old.Behind==behind)return;
        Write(()=>
        {
            var s=Get(old.Name);
            if(s.Since==old.Since && s.Root==old.Root && !s.Paused)Put(s.Name,s with {Behind=behind,Status=status});
        });
    }
    internal int Commit(Source old, string path, Batch batch, bool history, string? target, Action<int>? checkpoint=null,
        HashSet<(string Provider,string Group)>? startedInRound=null,MatchRound? round=null)
    {
        int changed = 0; HashSet<(string Provider,string Group)> started=[];
        Dictionary<string,long> activity=[];
        if(!history && old.AutoGroup)
        {
            round??=BeginRound(old);
            if(round!=null)CheckBatch(old,batch.Items,round);
        }
        Write(() =>
        {
            var s = Get(old.Name);
            Require(s.Reviewed && (history || !s.Paused) && s.Since == old.Since && s.Root == old.Root, "来源状态已变化");
            var modes=history?[]:Modes(s);
            var routes=round!=null && Current(round,s) && ConfigurationStamp?.Invoke(s)==round.Stamp?Routes(s.Name).ToDictionary(r=>r.Tag):null;
            bool routed=false;
            Dictionary<string,ProviderRoute>? resolved=routes!=null?new():null;
            var contributions=new Contributions();
            Dictionary<string,Edition> editions=[];
            Dictionary<string,string> currencies=[];
            Dictionary<string,string> modelNames=[];
            HashSet<string> discovered=[];
            int defaultOffset=Settings.Offset;
            bool zones=One("SELECT 1 FROM config WHERE k LIKE 'zone:%' LIMIT 1")!=null;
            foreach (var raw in batch.Items.OrderBy(x => x.At))
            {
                if (!raw.Tokens.Valid || (raw.At < s.Since) != history || raw.Started < s.Since && !history || raw.At > Now + 300000) continue;
                if(!modelNames.TryGetValue(raw.Model,out var name))modelNames[raw.Model]=name=ModelId(raw.Model);
                var u=raw.Model==name?raw:raw with {Model=name};
                var pair=s.Name=="Codex" && u.Turn!=null;
                if(pair && PairCodex(u,contributions)) continue;
                if (Run("INSERT OR IGNORE INTO seen VALUES($0,$1)", s.Name, u.Key) == 0) continue;
                if(discovered.Add(u.Model))DiscoverModel(u.Model);
                int offset=zones?OffsetAt(u.At,defaultOffset):defaultOffset;
                string day = Day(u.At, offset);
                string? session=null;
                long? branch = history ? null : Branch(s.Name,u,day,offset,out session);
                var mode=modes.LastOrDefault(m=>m.At<=u.At);
                bool automatic=mode?.Auto==true;
                string? version=target;
                if(automatic)
                {
                    routed=true;
                    version=round!=null && routes!=null && mode==modes.Last() && s.CheckedAt!=0?
                        RouteVersion(s,u,routes,round.Matches,round.Floor,round.At,mode!.At,editions,resolved!):null;
                }
                else if(!history)version=ManualVersion(s.Name,session!,u.At);
                var measured=EstimateTiming(u,branch);
                var fact=new Fact(s.Name,measured,day,offset,branch,Classified:true);
                Edition? edition=null;
                if(version!=null)
                {
                    if(!editions.TryGetValue(version,out edition))editions[version]=edition=Version(version);
                    if(!currencies.TryGetValue(edition.Provider,out var unit))currencies[edition.Provider]=unit=Find<Provider>("providers",edition.Provider).Currency;
                    fact=Price(fact,edition,unit);
                }
                if (!history && !automatic && u.Started is long start &&
                    (start<mode?.At || ManualChanged(s.Name,session!,start,u.At)))
                    fact = fact with { Amount = null, Parts = null };
                if (branch!=null && fact.Provider!=null && One("SELECT 1 FROM branches WHERE id=$0 AND number=1 AND first=$1",branch,u.At)!=null)
                    started.Add((fact.Provider,edition!.Group));
                if(branch!=null && fact.Provider!=null)activity[fact.Provider]=u.At;
                Record(fact);
                if(pair)
                    Run("INSERT INTO codex_pairs VALUES(last_insert_rowid(),$0,$1,$2)",CodexSignature(u),u.Response==null?u.Key:null,u.Response);
                if(automatic && routes!=null && branch!=null)TrackMatch(round!,u,branch.Value,version);
                Contribute(fact,1,contributions); changed++;
            }
            FlushBatch(contributions);
            if(activity.Count>0)RememberTrayActivity(activity.Select(x=>(x.Key,x.Value)));
            if(routed && routes?.Count>0)
            {
                Put(RouteKey(s.Name),routes.Values.ToArray());
                if(routes.Values.Any(r=>r.Tag!="" && r.Matched!=null))s=s with {GroupNotice=null};
            }
            if(!history)
            {
                Run("INSERT OR REPLACE INTO checkpoints VALUES($0,$1,$2)",s.Name,path,Pack(batch.Cursor));
                if(s.Name!="Zcode")StoreStamp(s.Name,path,new(batch.Cursor.Identity,batch.Cursor.Modified,batch.Cursor.ObservedLength));
            }
            checkpoint?.Invoke(changed);
            if (changed > 0) Put(s.Name, s with { Revision = s.Revision + 1 });
        });
        if(startedInRound!=null)startedInRound.UnionWith(started);
        else if(!history)
        {
            foreach(var provider in started.Select(x=>x.Provider).Distinct())AccountStarted?.Invoke(provider);
            foreach(var item in started)SessionStarted?.Invoke(item.Provider,item.Group);
            if(changed>0)ActivityChanged?.Invoke();
        }
        return changed;
    }
    Usage EstimateTiming(Usage u,long? branch)
    {
        if(u.Duration!=null || u.Tokens.Output==0 || (u.OutputEnd??u.At)-u.Started>=1000)return u;
        // Only the preceding output of this uninterrupted branch can anchor a rough interval.
        // Batch ingestion, a restart and an out-of-order replay never create a new clock.
        long duration=60000;
        if(branch!=null && One("SELECT data FROM facts WHERE branch=$0 ORDER BY at DESC,id DESC LIMIT 1",branch) is string json)
        {
            var previous=Unpack<Fact>(json).U;
            var gap=u.At-previous.At;
            if(previous.Model==u.Model && previous.Tokens.Output>0 && previous.Duration is not <100 && gap is >=1000 and <480000)
                duration=Math.Min(duration,gap);
        }
        return u with {EstimateMs=duration};
    }
    long Branch(string source, Usage u, string day,int offset,out string session)
    {
        var prev = Rows("SELECT id,session,number,last FROM branches WHERE source=$0 AND raw=$1 AND first<=$2 ORDER BY last DESC LIMIT 1", source,u.Session,u.At).FirstOrDefault();
        var next = Rows("SELECT id,session,number,first,last,model FROM branches WHERE source=$0 AND raw=$1 AND first>$2 AND first<$3 ORDER BY first LIMIT 1", source,u.Session,u.At,u.At+3600000).FirstOrDefault();
        var gap=prev==null ? long.MaxValue : u.At-(long)prev[3]!;
        session=gap<3600000 ? (string)prev![1]! : next!=null ? (string)next[1]! : Id();
        var number=gap<3600000 ? (long)prev![2]! : 0;
        if(next==null && gap<480000)
        {
            if(gap>=0) Run("UPDATE branches SET last=$0,model=$1 WHERE id=$2",u.At,u.Model,prev![0]);
            if(u.Started<u.At) NumberSession(source,session,u,offset);
            return (long)prev![0]!;
        }
        if(next!=null && (string)next[1]! != session)
        {
            MergeSpeeds(session,(string)next[1]!);
            RetireNumber((string)next[1]!,session);
            summaries.Remove(source);
            Run("UPDATE branches SET session=$0 WHERE session=$1",session,next[1]);
        }
        long branch;
        if(next!=null && (long)next[3]!-u.At<480000)
        {
            if(gap<480000)
            {
                // A late event can join two branches. Correct both the index and the saved fact atomically.
                branch=(long)prev![0]!;
                Run("UPDATE branches SET last=$0,model=$1 WHERE id=$2",next[4],next[5],branch);
                foreach(var r in Rows("SELECT id,data FROM facts WHERE branch=$0",next[0]))
                    Run("UPDATE facts SET branch=$0,data=$1 WHERE id=$2",branch,Pack(Unpack<Fact>(r[1]) with { Branch=branch }),r[0]);
                MergePostings(branch,(long)next[0]!);
                MergeArchive(branch,(long)next[0]!);
                Run("DELETE FROM branches WHERE id=$0",next[0]);
            }
            else
            {
                branch=(long)next[0]!;
                Run("UPDATE branches SET first=$0,day=$1 WHERE id=$2",u.At,day,branch);
            }
        }
        else if(gap<480000)
        {
            branch=(long)prev![0]!;
            if(gap>=0) Run("UPDATE branches SET last=$0,model=$1 WHERE id=$2",u.At,u.Model,branch);
        }
        else
        {
            Run("INSERT INTO branches(source,raw,session,number,first,last,day,model) VALUES($0,$1,$2,$3,$4,$4,$5,$6)",source,u.Session,session,number+1,u.At,day,u.Model);
            branch=(long)One("SELECT last_insert_rowid()")!;
        }
        if(next!=null)
        {
            int ordinal=0;
            foreach(var r in Rows("SELECT id FROM branches WHERE session=$0 ORDER BY first",session))
                Run("UPDATE branches SET number=$0 WHERE id=$1",++ordinal,r[0]);
        }
        NumberSession(source,session,u,offset);
        return branch;
    }
}
