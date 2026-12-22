using static Deck.Rules;
using Deck.Sources;
using Microsoft.Data.Sqlite;

namespace Deck;

public record Scope(string Source, string Target, long[]? Branches = null, long? From = null, long? Until = null, string? Missing = null, string? Reason = null,bool VerifiedOnly=false,string? Session=null);
public record Impact(string? Provider, string? Version, string? Currency, int Count, decimal? Before, decimal After, decimal WalletDelta, string? Group=null, decimal? Factor=null);
public record Preview(string Id, Scope Scope, int Count, int Skipped, Impact[] Impacts, int MissingPrice=0);
internal record Change(long Id, Fact Before, Fact After);

public sealed partial class Ledger
{
    sealed record Draft(Preview Info,long Revision,string? OldestDay);
    const string DraftKey="draft:reprice";
    const string ImportKey="draft:import";
    readonly object importGate = new();
    string DayAgo(int days) => Day(Now - days * 86400000L, Settings.Offset);
    Edition ValidateScope(Scope scope)
    {
        var source=Get(scope.Source);
        var edition=scope.VerifiedOnly?ActiveEdition(scope.Target):CurrentEdition(scope.Target);
        if(scope.VerifiedOnly)
            Require(source.AutoGroup && Candidate(edition.GroupId) && scope.Branches?.Length==1 && scope.Missing==null,"自动证据或关联已失效");
        if(scope.Session!=null)Require(scope.Missing==null,"请选择时间或分支范围");
        Require((scope.Reason?.Length ?? 0) <= 256);
        if (scope.Branches != null)
        {
            Require(scope.Branches.Length is > 0 and <= 500);
            foreach (var b in scope.Branches)
                Require(One("SELECT 1 FROM branches WHERE id=$0 AND source=$1 AND day BETWEEN $2 AND $3", b, scope.Source, DayAgo(6), DayAgo(0)) != null, "分支不在七天范围内");
        }
        else if (scope.Missing == null)
            Require(scope.From % 60000 == 0 && scope.Until % 60000 == 0 && scope.From >= Now - 86400000 && scope.Until <= Now && scope.From < scope.Until,
                "请选择近 24 小时内的完整分钟");
        return edition;
    }

    public record Suggestion(long Branch,string Session,long Slot,long Start,long End,string Target,string Group,decimal Factor,long Count);
    public Suggestion[] Suggestions(string source,CancellationToken cancel=default)
    {
        lock(gate)
        {
            if(!Get(source).AutoGroup)return [];
            return StreamRows("""
                SELECT b.id,b.session,s.serial,min(f.at),max(f.at),r.version,count(*)
                FROM branches b JOIN facts f ON f.branch=b.id JOIN session_numbers s USING(session)
                JOIN route_proof r ON r.fact=f.id JOIN price_history h ON h.version=r.version
                LEFT JOIN price_history old ON old.version=f.version
                WHERE b.source=$0 AND b.day BETWEEN $1 AND $2 AND h.group_id IS NOT old.group_id
                GROUP BY b.id,r.version ORDER BY max(f.at) DESC LIMIT 25
                """,cancel,source,DayAgo(6),DayAgo(0)).Select(row=>
                {
                    var v=Version((string)row[5]!);
                    return new Suggestion((long)row[0]!, (string)row[1]!, (long)row[2]!, (long)row[3]!, (long)row[4]!,
                        v.Id,v.GroupId,v.Factor,(long)row[6]!);
                }).Where(x=>Candidate(x.Group)).ToArray();
        }
    }

    // Only a small summary crosses the bridge. SQLite owns the exact, frozen before-images.
    Draft? ReadDraft()=>One("SELECT v FROM config WHERE k=$0",DraftKey) is string data?Unpack<Draft>(data):null;
    bool Intact(Preview p)=>One("""
        SELECT 1 FROM reprice_members m LEFT JOIN facts f ON f.id=m.id
        WHERE f.data IS NULL OR f.data<>m.original LIMIT 1
        """)==null && (long)One("SELECT count(*) FROM reprice_members")! == p.Count;
    void ClearDraft()=>Run("DELETE FROM reprice_members; DELETE FROM config WHERE k=$0",DraftKey);
    public void DiscardPreview(string id)=>Write(()=>{if(ReadDraft()?.Info.Id==id)ClearDraft();});
    public Preview? PendingPreview()
    {
        lock(gate)
        {
            var p=ReadDraft()?.Info;
            if(p==null)return null;
            try { ValidateScope(p.Scope); if(Intact(p))return p; }
            catch(InvalidDataException) { }
            Write(ClearDraft);
            return null;
        }
    }
    sealed class ImpactTotals
    {
        public int Count;
        public decimal? Before=0;
        public decimal After,Wallet;
    }
    public Preview Preview(Scope scope)
    {
        Preview? result=null;
        Write(()=>
        {
            var target=ValidateScope(scope);
            long revision=Get(scope.Source).Revision;
            if(ReadDraft() is { } old && old.Revision==revision && Pack(old.Info.Scope)==Pack(scope) && Intact(old.Info))
            {
                result=old.Info with {Id=Id()};
                Put(DraftKey,new Draft(result,revision,old.OldestDay));
                return;
            }
            ClearDraft();
            var currency=ActiveProvider(target.Provider).Currency;
            string filter = scope.Branches != null ? $"branch IN ({string.Join(',', scope.Branches)})" :
                scope.Missing != null ? "model=$1 AND amount IS NULL" : "at >= $1 AND at < $2";
            if(scope.Session!=null)filter+=" AND branch IN (SELECT id FROM branches WHERE session=$3)";
            if(scope.VerifiedOnly)filter+="""
                 AND EXISTS(SELECT 1 FROM route_proof r JOIN price_history p ON p.version=r.version
                    LEFT JOIN price_history original ON original.version=facts.version
                    WHERE r.fact=facts.id AND r.version=$4 AND p.group_id IS NOT original.group_id)
                """;
            int rows=0,count=0,missing=0;
            string? oldest=null;
            decimal total=0,wallet=0;
            Dictionary<(string? Provider,string? Version,string? Currency),ImpactTotals> groups=[];
            using var save=Cmd("INSERT INTO reprice_members SELECT id,data FROM facts WHERE id=$0",0);
            save.Prepare();
            foreach(var row in StreamRows($"SELECT id,data FROM facts WHERE source=$0 AND {filter} LIMIT 5001",default,
                scope.Source,(object?)scope.Missing??scope.From,scope.Until,scope.Session,scope.Target))
            {
                Require(++rows<=5000,"请缩小范围，每次最多 5000 笔");
                var f=Unpack<Fact>(row[1]);
                var next=Price(f,target,currency);
                if(next.Amount is not decimal value){missing++;continue;}
                if(next.Version==f.Version && next.Amount==f.Amount)continue;
                if(oldest==null || string.CompareOrdinal(f.Day,oldest)<0)oldest=f.Day;
                save.Parameters[0].Value=row[0];
                save.ExecuteNonQuery();
                var key=(f.Provider,f.Version,f.Currency);
                if(!groups.TryGetValue(key,out var g))groups[key]=g=new();
                g.Count++; g.Before+=f.Amount; g.After+=value;
                count++; total+=value;
                if(f.Branch!=null){g.Wallet+=f.Amount??0;wallet-=value;}
            }
            List<Impact> impacts=[];
            foreach(var (key,g) in groups)
            {
                var v=key.Version==null?null:Version(key.Version);
                impacts.Add(new(key.Provider,key.Version,key.Currency,g.Count,g.Before,g.After,g.Wallet,v?.Group,v?.Factor));
            }
            if(count>0)impacts.Add(new(target.Provider,target.Id,currency,count,null,total,wallet,target.Group,target.Factor));
            result=new Preview(Id(),scope,count,rows-count,impacts.ToArray(),missing);
            if(count>0)Put(DraftKey,new Draft(result,revision,oldest));
        });
        return result!;
    }
    public Preview Confirm(string id)
    {
        Preview? result = null;
        Write(() =>
        {
            if (One("SELECT data FROM audit WHERE id=$0", id) is string data) { result = Unpack<Preview>(data); return; }
            var p=ReadDraft()?.Info??throw new InvalidDataException("预览已失效");
            Require(p.Id==id && p.Count>0,"预览已失效");
            var target=ValidateScope(p.Scope);
            var currency=ActiveProvider(target.Provider).Currency;
            Require(Intact(p),"账目已变化，请重新预览");
            var contributions=new Contributions();
            IEnumerable<Change> ApplyChanges()
            {
                foreach(var row in StreamRows("SELECT id,original FROM reprice_members",default))
                {
                    var fact=Unpack<Fact>(row[1]);
                    var next=Price(fact,target,currency) with {Revision=fact.Revision+1};
                    var data=Pack(next);
                    Contribute(fact,-1,contributions); Contribute(next,1,contributions);
                    Run("UPDATE facts SET provider=$0,version=$1,amount=$2,data=$3 WHERE id=$4",next.Provider,next.Version,
                        next.Amount!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),data,row[0]);
                    Run("INSERT INTO changes VALUES($0,$1,$2,$3)",id,row[0],row[1],data);
                    yield return new((long)row[0]!,fact,next);
                }
            }
            PostCorrections(ApplyChanges());
            FlushBatch(contributions);
            charts.Remove(p.Scope.Source);
            summaries.Remove(p.Scope.Source);
            var source = Get(p.Scope.Source); Put(source.Name, source with { Revision = source.Revision + 1 });
            Run("INSERT INTO audit VALUES($0,$1)", id, Pack(p)); result = p;
            ClearDraft();
        });
        return result!;
    }
    public record ImportPlan(string Id, int Files, long Since, long? From, long Until, int Index=0, int Count=0, string? Version=null);
    sealed record LegacyJob(ImportPlan Plan,Source Source,List<Boundary> Files,Cursor Cursor);
    sealed record ImportJob(ImportPlan Plan,Source Source,Cursor Cursor);
    void SaveBoundaries(string job,List<Boundary> files,CancellationToken cancel=default,int start=0)
    {
        using var insert=Cmd("INSERT INTO import_files VALUES($0,$1,$2)",job,0,"");
        insert.Prepare();
        for(int i=start;i<files.Count;i++)
        {
            cancel.ThrowIfCancellationRequested();
            insert.Parameters[1].Value=i;
            insert.Parameters[2].Value=Pack(files[i]);
            insert.ExecuteNonQuery();
        }
    }
    ImportJob? ImportDraft()=>One("SELECT v FROM config WHERE k=$0",ImportKey) is string json?Unpack<ImportJob>(json):null;
    void ClearImportDraft(ImportJob draft)
    {
        Run("DELETE FROM import_files WHERE job=$0",draft.Plan.Id);
        Run("DELETE FROM config WHERE k=$0",ImportKey);
    }
    void RemoveImport(string name)
    {
        if(PendingImport(name) is {} pending)
        {
            Run("DELETE FROM import_files WHERE job=$0",pending.Id);
            Run("DELETE FROM imports WHERE source=$0",name);
        }
    }
    public ImportPlan? PendingImport(string source)
    {
        lock (gate) return One("SELECT data FROM imports WHERE source=$0",source) is string data ? Unpack<ImportJob>(data).Plan : null;
    }
    public ImportPlan Plan(string source, CancellationToken cancel = default, long? from=null, long? until=null)
    {
        var s = Get(source); Require(s.Reviewed, "请先复核来源");
        until ??= s.Since;
        Require(until<=s.Since && (from==null || from>=0 && from<until),"请选择早于来源启用时刻的有效区间");
        var files = Reader.Discover(source, s.Root, cancel);
        var plan=new ImportPlan(Id(),files.Count,s.Since,from,until.Value);
        Write(()=>
        {
            Require(Get(source) is {Reviewed:true} current && current.Root==s.Root && current.Since==s.Since,"来源状态已变化");
            if(ImportDraft() is {} old)ClearImportDraft(old);
            SaveBoundaries(plan.Id,files,cancel);
            Put(ImportKey,new ImportJob(plan,s,new()));
        });
        return plan;
    }
    public void DiscardImport(string id)=>Write(()=>
    {
        if(ImportDraft() is {} draft && draft.Plan.Id==id)ClearImportDraft(draft);
    });
    public int Import(string id, string? version = null, CancellationToken cancel = default)
    {
        Require(System.Threading.Monitor.TryEnter(importGate),"正在补采");
        try
        {
            ImportJob job;
            lock (gate)
            {
                var preview=ImportDraft();
                if(preview!=null && preview.Plan.Id==id)
                {
                    if(version!=null) CurrentEdition(version);
                    job=preview with { Plan=preview.Plan with {Version=version} };
                }
                else
                    job=Rows("SELECT data FROM imports").Select(r=>Unpack<ImportJob>(r[0])).FirstOrDefault(x=>x.Plan.Id==id)
                        ?? throw new InvalidDataException("补采预览已过期");
                if(job.Plan.Version!=null) ActiveEdition(job.Plan.Version);
                Require(Get(job.Source.Name) is {Reviewed:true} current && current.Root==job.Source.Root && current.Since==job.Source.Since,"来源状态已变化");
                Write(()=>
                {
                    if(preview?.Plan.Id==id)
                    {
                        RemoveImport(job.Source.Name);
                        Run("DELETE FROM config WHERE k=$0",ImportKey);
                    }
                    Run("INSERT OR REPLACE INTO imports VALUES($0,$1)",job.Source.Name,Pack(job));
                });
            }
            var plan=job.Plan;
            while(plan.Index<plan.Files)
            {
                cancel.ThrowIfCancellationRequested();
                Boundary file;
                lock(gate)file=One("SELECT data FROM import_files WHERE job=$0 AND position=$1",id,plan.Index) is string data?
                    Unpack<Boundary>(data):throw new InvalidDataException("补采边界已失效");
                var pos=job.Cursor.Position;
                var batch=Reader.Read(job.Source.Name,file,job.Cursor,cancel,Now);
                batch.Items.RemoveAll(u=>u.At<plan.From || u.At>=plan.Until);
                var next=!batch.More || batch.Cursor.Position==pos || job.Source.Name=="Zcode" && batch.Cursor.Position>=file.Length;
                Commit(job.Source,file.Path,batch,true,plan.Version,added=>
                {
                    if(next)Run("DELETE FROM import_files WHERE job=$0 AND position=$1",id,plan.Index);
                    plan=plan with { Index=plan.Index+(next?1:0),Count=plan.Count+added };
                    job=job with { Plan=plan,Cursor=next?new():batch.Cursor };
                    Run("UPDATE imports SET data=$0 WHERE source=$1",Pack(job),job.Source.Name);
                });
            }
            Write(()=>Run("DELETE FROM imports WHERE source=$0",job.Source.Name));
            return plan.Count;
        }
        finally { System.Threading.Monitor.Exit(importGate); }
    }
    // Hour aggregates are maintained at ingestion. Preserve unposted wallet evidence,
    // immutable identities, price versions and the independent correction audit.
    internal void Compact() => Write(() =>
    {
        if(ReadDraft() is {} draft && (draft.Info.Scope.From<Now-86400000 ||
            string.CompareOrdinal(draft.OldestDay,DayAgo(7))<0))
            ClearDraft();
        if(One("""
            SELECT 1 FROM dirty WHERE day<$0 UNION ALL SELECT 1 FROM staged WHERE day<$0
            UNION ALL SELECT 1 FROM speed_dirty WHERE day<$0 UNION ALL SELECT 1 FROM staged_sessions
            UNION ALL SELECT 1 FROM progress WHERE day<$0 AND official=0 LIMIT 1
            """,DayAgo(7))!=null)return;
        Run("DELETE FROM published WHERE day<$0 AND hour>=0",DayAgo(30));
        foreach(var row in Rows("""
                SELECT id,branch,data FROM facts WHERE day<$0 AND (provider IS NULL OR branch IS NULL OR settled=1 OR amount IS NULL) AND id NOT IN (SELECT id FROM reprice_members) AND NOT EXISTS(SELECT 1 FROM route_proof r WHERE r.fact=facts.id AND r.version<>facts.version)
                ORDER BY day LIMIT 500
            """, DayAgo(7)))
        {
            if(row[1] is long branch)
            {
                var f=Unpack<Fact>(row[2]);
                Archive(branch,f.Day,f.U.Model,f.Provider??"",f.Version??"",CostSlice(f));
            }
            Run("DELETE FROM facts WHERE id=$0",row[0]);
        }
        Run("DELETE FROM route_proof WHERE fact IN (SELECT r.fact FROM route_proof r LEFT JOIN facts f ON f.id=r.fact WHERE f.id IS NULL LIMIT 500)");
        const string key = " WHERE day=$0 AND source=$1 AND model=$2 AND provider=$3 AND version=$4 AND history=$5";
        foreach (var row in Rows("SELECT day,source,model,provider,version,history,hour,data FROM buckets WHERE day<$0 AND hour>=0 LIMIT 200", DayAgo(30)))
        {
            var args = row[..6];
            var daily = One("SELECT data FROM buckets" + key + " AND hour=-1", args) is string data ? Unpack<Totals>(data) : new();
            var hour=Unpack<Totals>(row[7]);
            daily.Merge(hour);
            Run("INSERT OR REPLACE INTO buckets VALUES($0,-1,$1,$2,$3,$4,$5,$6)", [..args, Pack(daily)]);
            Run("DELETE FROM buckets" + key + " AND hour=$6", [..args, row[6]]);
        }
    });
    public void Backup(string destination)
    {
        lock (gate)
        {
            destination = LocalPath(destination);
            Require(!Under(destination, home) && !Path.Exists(destination) && All.All(s=>s.Root=="" || !Under(destination,s.Root)), "请选择独立的新文件");
            var temporary = destination + "." + Id();
            try
            {
                using (var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = temporary, Pooling = false }.ToString()))
                {
                    target.Open(); db.BackupDatabase(target);
                    using var cmd = target.CreateCommand();
                    cmd.CommandText = "PRAGMA journal_mode=DELETE";
                    cmd.ExecuteNonQuery();
                    cmd.CommandText = "PRAGMA secure_delete=ON; DELETE FROM imports; DELETE FROM import_files; DELETE FROM reprice_members; DELETE FROM route_proof; DELETE FROM manual_routes; DELETE FROM config WHERE k IN ('tray-slots','draft:reprice','draft:import') OR k LIKE 'first-models:%' OR k LIKE 'binding:%' OR k LIKE 'web-factors:%' OR k LIKE 'ratio:%' OR k LIKE 'group-key:%' OR k LIKE 'provider-routes:%' OR k LIKE 'group-modes:%' OR k LIKE 'confirmed-key:%'; VACUUM";
                    cmd.ExecuteNonQuery();
                    cmd.CommandText="PRAGMA integrity_check";
                    Require((string?)cmd.ExecuteScalar()=="ok","备份一致性检查失败");
                    cmd.CommandText="PRAGMA foreign_key_check";
                    Require(cmd.ExecuteScalar()==null,"备份引用检查失败");
                }
                File.Move(temporary,destination);
            }
            finally { File.Delete(temporary); }
        }
    }
    public static void Restore(string file, string target)
    {
        target = LocalPath(target); file = LocalPath(file);
        Require(!Path.Exists(target) && File.Exists(file), "需要全新恢复目录");
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open(); using var cmd = db.CreateCommand();
        object? Read(string sql) { cmd.CommandText = sql; return cmd.ExecuteScalar(); }
        var version = (long)Read("PRAGMA user_version")!;
        Require(version is 101 or 102 or 103 or 104 or 105 or 106 or 107 or 108 or 109 && Read("PRAGMA integrity_check") as string == "ok" && Read("PRAGMA foreign_key_check") == null, "备份格式或完整性错误");
        CheckSchema(db,version);
        var staging = target + ".restoring-" + Id();
        Require(!Path.Exists(staging));
        Directory.CreateDirectory(staging);
        try
        {
            using (var copy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(staging,"deck.sqlite"), Pooling = false }.ToString()))
            {
                copy.Open(); db.BackupDatabase(copy);
            }
            using (var clean = new Ledger(staging))
            {
                clean.Write(() =>
                {
                    foreach (var name in Rules.Sources)
                    {
                        var s = clean.Get(name);
                        Require(s.Name == name && s.Root != null && (s.Root == "" || Path.IsPathFullyQualified(s.Root) && !Under(target,s.Root)), "来源信息无效或与恢复目录重叠");
                        clean.Put(name, s with { Version=s.AutoGroup?null:s.Version, ManualGroups=s.AutoGroup?[]:s.ManualGroups,AutoGroup=false, GroupNotice=null, CheckedAt=0, Paused = true, Reviewed = false, Behind = true, Status = s.Root == "" ? "未启用" : "待复核" });
                    }
                    var settings = clean.Settings;
                    Require(settings.Offset is >= -720 and <= 840 && settings.Interval is >= 1 and <= 5);
                    clean.Put("settings", settings with { Startup = false });
                    clean.Run("DELETE FROM imports");
                    clean.Run("DELETE FROM import_files; DELETE FROM reprice_members; DELETE FROM route_proof; DELETE FROM manual_routes; DELETE FROM config WHERE k IN ('tray-slots','draft:reprice','draft:import') OR k LIKE 'first-models:%' OR k LIKE 'binding:%' OR k LIKE 'web-factors:%' OR k LIKE 'ratio:%' OR k LIKE 'group-key:%' OR k LIKE 'provider-routes:%' OR k LIKE 'group-modes:%' OR k LIKE 'confirmed-key:%'");
                });
            }
            Directory.Move(staging, target);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }
}
