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
        Dictionary<string,decimal>? costs;
        bool incomplete;
        int flags;
        public decimal? Rate=>Covered>0?100m*Read/Covered:null;
        public void Hit(Tokens t)
        {
            if(t.Read is long read){Read+=read;Covered+=t.Input;}
        }
        public void Add(Sample s,long at)
        {
            Hit(s.U.Tokens);
            var t=s.U.Tokens;
            flags|=Totals.Warning(t,s.U.Compact);
            Speed.Add(s.U.Tokens.Output,s.U.Duration,s.U.Started,at,1,s.U.EstimateMs,s.U.OutputEnd);
            if(s.Currency!=null && s.Amount!=null)
            {
                costs??=[];
                costs[s.Currency]=costs.GetValueOrDefault(s.Currency)+s.Amount.Value;
            }
            else incomplete=true;
        }
        public Minute Finish()=>new(Rate,Speed.Value,Speed.Basis,incomplete?null:costs,flags);
    }
    // Keep three occupied minutes only, even for very long generations. Clip both
    // numerator and denominator by the same fraction at each minute boundary.
    readonly record struct Slice(decimal Output,long Millis,bool Estimated);
    sealed record HitSummary(long Until,long LastId,long Read,long Covered,Speed Average,Dictionary<long,Slice> Recent,Dictionary<string,decimal> Cost,long Unknown,long Tokens)
    {
        public void Add(ReadingUsage u,long at)
        {
            if(u.Tokens.Output<=0 || u.Duration is <100)return;
            var finish=u.OutputEnd??at;
            var length=u.Duration??u.EstimateMs??(u.Started is long start && finish-start>=1000?finish-start:60000);
            Average.Add(u.Tokens.Output,u.Duration,u.Started,at,1,u.EstimateMs,u.OutputEnd);
            var first=finish-length;
            for(long m=(finish-1)/60000*60000,i=0;i<3 && m+60000>first;m-=60000,i++)
            {
                var elapsed=Math.Min(m+60000,finish)-Math.Max(m,first);
                var old=Recent.GetValueOrDefault(m);
                Recent[m]=new(old.Output+(decimal)u.Tokens.Output*elapsed/length,
                    old.Millis+elapsed,old.Estimated||u.Duration==null);
                if(Recent.Count>3)Recent.Remove(Recent.Keys.Min());
            }
        }
        public decimal? Value=>Recent.Count>0?1000m*Recent.Values.Sum(v=>v.Output)/Recent.Values.Sum(v=>v.Millis):null;
        public string? Basis=>Recent.Count==0?null:Recent.Values.Any(v=>v.Estimated)?"请求估算":"生成计时";
    }
    readonly Dictionary<string,Dictionary<string,HitSummary>> summaries=[];
    // One chart per source. Finished buckets are reusable until a late arrival or a correction.
    sealed record Chart(string Session,long End,long LastId,Minute?[] Points);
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
            if(chart!=null && (chart.Session!=selected || chart.End<=begin || chart.End>end || !summaries.ContainsKey(source) || chart.LastId<latest &&
                One("""
                    SELECT 1 FROM facts f JOIN branches b ON b.id=f.branch
                    WHERE b.session=$0 AND f.id>$1 AND f.at>=$2 AND f.at<$3 LIMIT 1
                    """,selected,chart.LastId,begin,chart.End)!=null))chart=null;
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
                var summary=new HitSummary(until,latest,0,0,new(),saved==null?[]:new(saved.Recent),
                    saved==null?[]:new(saved.Cost),saved?.Unknown??0,saved?.Tokens??0);
                var unknown=summary.Unknown;
                var tokens=summary.Tokens;
                if(saved==null && (long)row[4]!<now-6*86400000L)
                    foreach(var item in StreamRows("SELECT a.data FROM branches b JOIN branch_archive a ON b.id=a.branch WHERE b.session=$0",cancel,session))
                    {
                        var a=Unpack<BranchSlice>(item[0]);
                        tokens+=a.Tokens;unknown+=a.Unknown;
                        if(a.Unit!=null)summary.Cost[a.Unit]=summary.Cost.GetValueOrDefault(a.Unit)+a.Amount;
                    }
                if(saved!=null)summary.Average.Merge(saved.Average);
                var hits=new Counter{Read=saved?.Read??0,Covered=saved?.Covered??0};
                var since=session==selected?chart?.End??begin:until;
                const string interval="""
                    SELECT f.at,f.data,f.id FROM branches b JOIN facts f ON f.branch=b.id
                    WHERE b.session=$0 AND f.at>=$2 AND f.at<$1
                    """;
                // Avoid walking the entire branch for late arrivals on a cold or unchanged read.
                var from=Math.Min(since,saved?.Until??0);
                var samples=saved==null || saved.LastId>=latest
                    ? StreamRows(interval,cancel,session,until,from)
                    : StreamRows(interval+" UNION ALL "+"""
                        SELECT f.at,f.data,f.id FROM facts f JOIN branches b ON b.id=f.branch
                        WHERE b.session=$0 AND f.at<$2 AND f.id>$3
                        """,cancel,session,until,from,saved.LastId);
                foreach(var r in samples)
                {
                    var at=(long)r[0]!;
                    var isNew=saved==null || at>=saved.Until || (long)r[2]!>saved.LastId;
                    if(!isNew && (at<since || at>=end))continue;
                    var sample=Unpack<Sample>(r[1]);
                    if(isNew)
                    {
                        hits.Hit(sample.U.Tokens);
                        tokens+=sample.U.Tokens.Input+sample.U.Tokens.Output;
                        if(sample is {Amount:decimal amount,Currency:string unit})
                            summary.Cost[unit]=summary.Cost.GetValueOrDefault(unit)+amount;
                        else unknown++;
                        summary.Add(sample.U,at);
                    }
                    if(session==selected && at>=since && at<end)
                        (points[(at-end+3600000)/60000]??=new()).Add(sample,at);
                }
                if(fresh.Count<capacity-1 || session==selected || fresh.Count<capacity && selected!=null && fresh.ContainsKey(selected))
                    fresh[session]=summary with {Read=hits.Read,Covered=hits.Covered,Unknown=unknown,Tokens=tokens};
                directory.Add(new(session,(long)row[3]!, (long)row[4]!, (string)row[2]!,
                    Activity(now-(long)row[1]!),hits.Rate,summary.Value,summary.Basis,summary.Average.Value,summary.Average.Basis,row[5] as string,row[6] as string,summary.Cost,unknown,tokens));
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
            else charts[source]=new(selected,end,latest,minutes);
            return new(selected,directory.ToArray(),minutes,end);
        }
    }
}
