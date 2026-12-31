using System.Text.Json.Serialization;

namespace Deck;

// A compact, mergeable window shared by the live picker, session pages and retained branches.
public sealed class SessionTiming
{
    public readonly record struct Slice(decimal Output,long Millis,bool Estimated);
    internal readonly record struct Interval(long Output,long Finish,long Length,bool Estimated)
    {
        public long First=>Finish-Length;
        public long LastMinute=>(Finish-1)/60000*60000;
        public Slice At(long minute)
        {
            var elapsed=Math.Min(minute+60000,Finish)-Math.Max(minute,First);
            return new((decimal)Output*elapsed/Length,elapsed,Estimated);
        }
    }
    internal static Interval Measure(long output,long? duration,long? started,long at,long? estimate,long? ended)
    {
        var finish=ended??at;
        var length=duration??(estimate is >0?estimate.Value:started is long start && start>=0 && finish-start>=1000?finish-start:60000);
        return new(output,finish,length,duration==null);
    }
    public long WindowBranch {get;set;}
    public long Read {get;set;}
    public long Covered {get;set;}
    public Speed Average {get;set;}=new();
    public Dictionary<long,Slice> Recent {get;set;}=[];
    [JsonIgnore] public decimal? Rate=>Covered==0?null:100m*Read/Covered;
    [JsonIgnore] public decimal? Value=>Recent.Count>0?1000m*Recent.Values.Sum(v=>v.Output)/Recent.Values.Sum(v=>v.Millis):null;
    [JsonIgnore] public string? Basis=>Recent.Count==0?null:Recent.Values.Any(v=>v.Estimated)?"请求估算":"生成计时";

    internal void Add(Tokens tokens,long? duration,long? started,long at,long? estimate,long? ended,long branch=0)
    {
        if(tokens.Read is long read){Read+=read;Covered+=tokens.Input;}
        if(branch>WindowBranch){Recent.Clear();WindowBranch=branch;}
        if(tokens.Output<=0 || duration is <100)return;
        Average.Add(tokens.Output,duration,started,at,1,estimate,ended);
        if(branch<WindowBranch)return;
        var interval=Measure(tokens.Output,duration,started,at,estimate,ended);
        for(long m=interval.LastMinute,i=0;i<3 && m+60000>interval.First;m-=60000,i++)
            Include(m,interval.At(m));
    }
    void Include(long minute,Slice value)
    {
        var old=Recent.GetValueOrDefault(minute);
        Recent[minute]=new(old.Output+value.Output,old.Millis+value.Millis,old.Estimated||value.Estimated);
        if(Recent.Count>3)Recent.Remove(Recent.Keys.Min());
    }
    internal void Merge(SessionTiming value)
    {
        Read+=value.Read;Covered+=value.Covered;
        Average.Merge(value.Average);
        if(value.WindowBranch<WindowBranch)return;
        if(value.WindowBranch>WindowBranch){Recent.Clear();WindowBranch=value.WindowBranch;}
        foreach(var (minute,part) in value.Recent)Include(minute,part);
    }
}
