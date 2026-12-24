using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    readonly record struct WindowEntry(WindowUsage U,int Offset,string Day,string? Currency,decimal? Amount);
    readonly record struct WindowUsage(string Model,long At,Tokens Tokens,bool Compact,long? Duration,long? Started,long? EstimateMs,long? OutputEnd);
    public Report Usage(string source, bool rolling, string? session, bool hours,CancellationToken cancel=default,bool withSpeed=true)
    {
        lock (gate)
        {
            var now=Now; var offset=Settings.Offset;var today=Day(now,offset);var end=now/60000*60000;
            var report=new Report(new(), [], [], [], [], today,today);
            // With a stable billing offset only the oldest hour of a rolling day is partial.
            if((!rolling || One("SELECT 1 FROM config WHERE k LIKE 'zone:%' LIMIT 1")==null) &&
                One("SELECT 1 FROM facts WHERE source=$0 AND at>$1 LIMIT 1",source,now)==null)
            {
                var current=Local(now,offset).Hour;
                var start=now-86400000;
                var yesterday=rolling?Day(start,offset):today;
                if(rolling)
                {
                    var boundary=Midnight(yesterday)+(current+1)*3600000L;
                    IncludeFacts(report,source,start,boundary-1,end,null,hours,withSpeed,cancel);
                }
                foreach(var r in StreamRows("""
                    SELECT model,hour,data,day FROM buckets WHERE source=$0 AND day BETWEEN $1 AND $2
                    AND (day=$2 OR hour>$3) ORDER BY day,hour
                    """,cancel,source,yesterday,today,current))
                {
                    var t=ReportRow(r[2]);
                    var day=(string)r[3]!;
                    var open=day==today && (long)r[1]! ==current;
                    if(withSpeed && (open || rolling) && (t.Speed==null || t.Speed.Minutes>0))
                        return Window(source,now,today,end,rolling,hours,true,cancel);
                    if(!withSpeed || open || rolling)
                    {
                        if(!withSpeed)t.Speed=null;
                        t.Duration=t.Timed=t.Samples=0;
                    }
                    if(rolling)
                    {
                        // Match the per-request projection used for partial hours.
                        t.Classified=t.Breaks=t.LargeMisses=0;
                        Array.Clear(t.Components);
                    }
                    report.Total.Merge(t); Bucket(report.Models,(string)r[0]!).Merge(t);
                    if(hours)Bucket(report.Hours,$"{day[5..]} {r[1]:00}:00").Merge(t);
                }
                if(withSpeed)
                {
                    // Only completed minutes contribute to speed.
                    foreach(var r in StreamRows("SELECT model,at,data FROM facts WHERE source=$0 AND at>=$1 AND at<=$2 AND day=$3",
                        cancel,source,end,now,today))
                    {
                        var item=Unpack<WindowEntry>(r[2]);
                        var u=item.U;
                        var hour=Local(u.At,item.Offset).Hour;
                        if(hour!=current)return Window(source,now,today,end,rolling,hours,true,cancel);
                        void Remove(Totals t)=>t.Speed?.Add(u.Tokens.Output,u.Duration,u.Started,(long)r[1]!,-1,u.EstimateMs,u.OutputEnd);
                        Remove(report.Total);
                        Remove(Bucket(report.Models,(string)r[0]!));
                        if(hours)Remove(Bucket(report.Hours,$"{today[5..]} {current:00}:00"));
                    }
                }
                return report;
            }
            return Window(source,now,today,end,rolling,hours,withSpeed,cancel);
        }
    }
    Report Window(string source,long now,string today,long end,bool rolling,bool hours,bool withSpeed,CancellationToken cancel)
    {
        var report=new Report(new(), [], [], [], [], today,today);
        var start=rolling?now-86400000:Midnight(today)-(840L-Settings.Offset)*60000;
        IncludeFacts(report,source,start,now,end,rolling?null:today,hours,withSpeed,cancel);
        return report;
    }
    void IncludeFacts(Report report,string source,long start,long until,long end,string? day,bool hours,bool withSpeed,CancellationToken cancel)
    {
        foreach(var r in StreamRows("SELECT data FROM facts WHERE source=$0 AND at BETWEEN $1 AND $2",cancel,source,start,until))
        {
            var f=Unpack<WindowEntry>(r[0]);
            if(day!=null && f.Day!=day)continue;
            void Include(Totals t)
            {
                t.Add(f.U.Tokens,null,f.Currency,f.Amount,f.U.Compact);
                if(withSpeed && f.U.At<end)(t.Speed??=new()).Add(f.U.Tokens.Output,f.U.Duration,f.U.Started,f.U.At,1,f.U.EstimateMs,f.U.OutputEnd);
            }
            Include(report.Total);Include(Bucket(report.Models,f.U.Model));
            if(hours)Include(Bucket(report.Hours,Local(f.U.At,f.Offset).ToString("MM-dd HH:00")));
        }
    }
}
