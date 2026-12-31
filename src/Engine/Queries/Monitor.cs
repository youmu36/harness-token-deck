using static Deck.Rules;
namespace Deck;

public record SessionInfo(string Session,long Serial,long Started,string Model,string State,decimal? Rate,decimal? Tps,string? Basis,decimal? AverageTps,string? AverageBasis,string? GroupId,string? AssignedGroup,Dictionary<string,decimal> Cost,long Unknown,long Tokens);
public record Minute(decimal? Rate,decimal? Tps,string? Basis,Dictionary<string,decimal>? Cost,int Flags);
public record Monitor(string? Selected,SessionInfo[] Sessions,Minute?[] Minutes,long End);

public sealed partial class Ledger
{
    // Read just the counters needed for monitoring. Never use arrival or scan times as a clock.
    readonly record struct Sample(ReadingUsage U, decimal? Amount, string? Currency);
    readonly record struct ReadingUsage(Tokens Tokens,long? Duration,long? Started,long? EstimateMs,long? OutputEnd,bool Compact);
    sealed class Counter
    {
        public long Read, Covered;
        public readonly Speed Speed=new();
        decimal allocatedOutput;
        long allocatedMillis;
        Dictionary<string,decimal>? costs;
        bool incomplete;
        int flags;
        public decimal? Rate=>Covered>0?100m*Read/Covered:null;
        public void Hit(Tokens t)
        {
            if(t.Read is long read){Read+=read;Covered+=t.Input;}
        }
        public void Allocate(SessionTiming.Slice part)
        {
            allocatedOutput+=part.Output;
            allocatedMillis+=part.Millis;
        }
        public void Add(Sample s,long at,bool includeSpeed)
        {
            Hit(s.U.Tokens);
            var t=s.U.Tokens;
            flags|=Totals.Warning(t,s.U.Compact);
            if(includeSpeed)Speed.Add(t.Output,s.U.Duration,s.U.Started,at,1,s.U.EstimateMs,s.U.OutputEnd);
            if(s.Currency!=null && s.Amount!=null)
            {
                costs??=[];
                costs[s.Currency]=costs.GetValueOrDefault(s.Currency)+s.Amount.Value;
            }
            else incomplete=true;
        }
        public Minute Finish()
        {
            var tps=allocatedMillis==0?Speed.Value:
                1000m*(allocatedOutput+Speed.Output+Speed.ApproxOutput+Speed.Untimed)/(allocatedMillis+Speed.Time);
            return new(Rate,tps,allocatedMillis>0?"请求估算":Speed.Basis,incomplete?null:costs,flags);
        }
    }
    sealed record HitSummary(long Until,long LastId,SessionTiming Timing,Dictionary<string,decimal> Cost,long Unknown,long Tokens);
    readonly Dictionary<string,Dictionary<string,HitSummary>> summaries=[];
    // One chart per source. Finished buckets are reusable until a late arrival or a correction.
    sealed record Chart(string Session,long End,long Through,long LastId,Minute?[] Points);
    readonly Dictionary<string,Chart> charts=[];
    readonly Dictionary<string,long> monitorAccess=[];
    internal (int Sessions,long Hits,long Lookups) MonitorStats
    {
        get {lock(gate)return (summaries.Values.Sum(v=>v.Count),monitorHits,monitorLookups);}
    }
    long monitorHits,monitorLookups;
    void ReleaseMonitor(string source)
    {
        summaries.Remove(source);charts.Remove(source);monitorAccess.Remove(source);
    }
    void ExpireMonitors(long now)
    {
        foreach(var (name,at) in monitorAccess.ToArray())
        {
            if(now<at || now-at>=3600000)ReleaseMonitor(name);
            else if(now-at>=300000)
            {
                // Keep just the displayed session and its 60 points until the session timeout.
                if(!charts.TryGetValue(name,out var chart) || !summaries.TryGetValue(name,out var cache) ||
                    !cache.TryGetValue(chart.Session,out var selected))ReleaseMonitor(name);
                else if(cache.Count>1)summaries[name]=new(){[chart.Session]=selected};
            }
        }
    }
    public Monitor ReadMonitor(string source,string? requested,CancellationToken cancel=default)
    {
        lock(gate)
        {
            var now=Now;var end=now/60000*60000;
            ExpireMonitors(now);
            var config=Get(source);var automatic=config.AutoGroup;
            var sessions=StreamRows("""
                SELECT b.session,b.last,b.model,
                       s.serial,s.started,
                       (SELECT h.group_id FROM facts f LEFT JOIN route_proof r ON f.id=r.fact LEFT JOIN price_history h ON h.version=CASE WHEN $3 THEN r.version ELSE f.version END
                        WHERE f.branch=b.id AND f.at<=$2 AND f.at>=$4 ORDER BY f.at DESC,f.id DESC LIMIT 1),
                       (SELECT h.group_id FROM manual_routes m LEFT JOIN price_history h ON h.version=m.version
                        WHERE m.session=b.session AND m.at<=$2 ORDER BY m.at DESC,m.rowid DESC LIMIT 1)
                FROM branches b JOIN session_numbers s USING(session) WHERE b.source=$0 AND b.last>$1 AND b.first<=$2
                ORDER BY b.last DESC,b.id DESC
                """,cancel,source,now-3600000,now,automatic,automatic?Modes(config).Last().At:0).DistinctBy(x=>x[0]).ToArray();
            var selected=sessions.Any(x=>(string)x[0]! == requested)?requested:sessions.FirstOrDefault()?[0] as string;
            var chart=charts.GetValueOrDefault(source);
            var begin=end-3600000;
            var latest=(long?)One("SELECT max(id) FROM facts")??0;
            // A new Codex completion can backfill any of the 60 previously cached minutes.
            var codex=source=="Codex";
            if(chart!=null && (chart.Session!=selected || chart.End<=begin || chart.Through>now || !summaries.ContainsKey(source)))
                chart=null;
            if(chart!=null && (chart.LastId<latest || codex && chart.Through<now))
            {
                // Account for a previously ingested future timestamp becoming visible too.
                var first=chart.LastId<latest?begin:chart.Through+1;
                if(One("""
                    SELECT 1 FROM branches b JOIN facts f ON f.branch=b.id
                    WHERE b.session=$0 AND f.at>=$1 AND f.at<$2 AND (f.id>$3 OR f.at>$4)
                      AND (f.at<$5 OR coalesce(json_extract(f.data,'$.u.duration'),json_extract(f.data,'$.u.estimateMs'),
                           coalesce(json_extract(f.data,'$.u.outputEnd'),f.at)-json_extract(f.data,'$.u.started'))>=60000)
                    LIMIT 1
                    """,selected,first,codex?now+1:chart.End,chart.LastId,chart.Through,chart.End)!=null)chart=null;
            }
            var points=new Counter?[60];
            var directory=new List<SessionInfo>();
            var previous=summaries.GetValueOrDefault(source);
            var fresh=new Dictionary<string,HitSummary>();
            const int capacity=1024;
            foreach(var row in sessions)
            {
                var session=(string)row[0]!;
                var saved=previous?.GetValueOrDefault(session);
                var until=now+1;
                if(saved?.Until>until)saved=null;
                monitorLookups++;if(saved!=null)monitorHits++;
                // Copy before extending so a cancelled query cannot partially advance the cache.
                var summary=new HitSummary(until,latest,new(),
                    saved==null?[]:new(saved.Cost),saved?.Unknown??0,saved?.Tokens??0);
                var unknown=summary.Unknown;
                var tokens=summary.Tokens;
                if(saved==null && (long)row[4]!<now-6*86400000L)
                    foreach(var item in StreamRows("SELECT a.data FROM branches b JOIN branch_archive a ON b.id=a.branch WHERE b.session=$0",cancel,session))
                    {
                        var a=Unpack<BranchSlice>(item[0]);
                        tokens+=a.Tokens;unknown+=a.Unknown;
                        if(a.Timing!=null)summary.Timing.Merge(a.Timing);
                        if(a.Unit!=null)summary.Cost[a.Unit]=summary.Cost.GetValueOrDefault(a.Unit)+a.Amount;
                    }
                if(saved!=null)summary.Timing.Merge(saved.Timing);
                var since=session==selected?chart?.End??begin:until;
                const string interval="""
                    SELECT f.at,f.data,f.id,b.number FROM branches b JOIN facts f ON f.branch=b.id
                    WHERE b.session=$0 AND f.at>=$2 AND f.at<$1
                    """;
                // Avoid walking the entire branch for late arrivals on a cold or unchanged read.
                var from=Math.Min(since,saved?.Until??0);
                var samples=saved==null || saved.LastId>=latest
                    ? StreamRows(interval,cancel,session,until,from)
                    : StreamRows(interval+" UNION ALL "+"""
                        SELECT f.at,f.data,f.id,b.number FROM facts f JOIN branches b ON b.id=f.branch
                        WHERE b.session=$0 AND f.at<$2 AND f.id>$3
                        """,cancel,session,until,from,saved.LastId);
                foreach(var r in samples)
                {
                    var at=(long)r[0]!;
                    var isNew=saved==null || at>=saved.Until || (long)r[2]!>saved.LastId;
                    if(!isNew && (at<since || at>=end && (!codex || chart!=null)))continue;
                    var sample=Unpack<Sample>(r[1]);
                    var u=sample.U;
                    if(isNew)
                    {
                        tokens+=sample.U.Tokens.Input+sample.U.Tokens.Output;
                        if(sample is {Amount:decimal amount,Currency:string unit})
                            summary.Cost[unit]=summary.Cost.GetValueOrDefault(unit)+amount;
                        else unknown++;
                        summary.Timing.Add(u.Tokens,u.Duration,u.Started,at,u.EstimateMs,u.OutputEnd,codex?(long)r[3]!:0);
                    }
                    if(session!=selected || at<since)continue;
                    // Only throughput is apportioned. Cache, warnings and money belong
                    // to the single reported request, including when the report is late.
                    var span=SessionTiming.Measure(u.Tokens.Output,u.Duration,u.Started,at,u.EstimateMs,u.OutputEnd);
                    var spread=codex && span.Output>0 && span.Length>=60000 &&
                        (u.Started!=null || u.Duration!=null || u.EstimateMs>60000);
                    if(spread)
                        for(var m=Math.Min(span.LastMinute,end-60000);m>=since && m+60000>span.First;m-=60000)
                            (points[(m-begin)/60000]??=new()).Allocate(span.At(m));
                    if(at<end)(points[(at-begin)/60000]??=new()).Add(sample,at,!spread);
                }
                if(fresh.Count<capacity-1 || session==selected || fresh.Count<capacity && selected!=null && fresh.ContainsKey(selected))
                    fresh[session]=summary with {Unknown=unknown,Tokens=tokens};
                bool frozen=codex && now-(long)row[1]!>=480000;
                directory.Add(new(session,(long)row[3]!, (long)row[4]!, (string)row[2]!,
                    Activity(now-(long)row[1]!),summary.Timing.Rate,frozen?null:summary.Timing.Value,frozen?null:summary.Timing.Basis,
                    summary.Timing.Average.Value,summary.Timing.Average.Basis,row[5] as string,row[6] as string,summary.Cost,unknown,tokens));
            }
            if(selected==null)ReleaseMonitor(source);
            else
            {
                monitorAccess[source]=now;
                summaries[source]=fresh;
            }
            var minutes=points.Select(p=>p?.Finish()).ToArray();
            if(chart!=null)
            {
                int shift=(int)((end-chart.End)/60000);
                Array.Copy(chart.Points,shift,minutes,0,60-shift);
            }
            if(selected==null)charts.Remove(source);
            else charts[source]=new(selected,end,now,latest,minutes);
            return new(selected,directory.ToArray(),minutes,end);
        }
    }
}
