using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Globalization;
using Deck.Sources;
using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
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
    (List<Boundary> Files,bool Full,int Examined,bool More,int Start) ScanWindow(
        Source source,Discovery? watch,bool manual,CancellationToken cancel)
    {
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
        var start=more || previous==null?0:files.FindIndex(f=>comparer.Equals(f.Path,previous))+1;
        return (files,full,examined,more,start);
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
                var (files,full,examined,more,start)=ScanWindow(source,watch,manual,cancel);
                timer.Stop();
                int changes=0,bad=0,reads=0;
                long bytes=0;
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
                failures++;
                Mark(source,true,e switch
                {
                    IOException or UnauthorizedAccessException => "无法读取来源",
                    SqliteException sql => $"入账失败 · SQLite {sql.SqliteErrorCode}",
                    _ => "入账失败"
                });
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
}
