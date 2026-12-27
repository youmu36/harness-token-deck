using System.Text.Json.Serialization;

namespace Deck;

// A compact, mergeable window shared by the live picker, session pages and retained branches.
public sealed class SessionTiming
{
    public readonly record struct Slice(decimal Output,long Millis,bool Estimated);
    public long Read {get;set;}
    public long Covered {get;set;}
    public Speed Average {get;set;}=new();
    public Dictionary<long,Slice> Recent {get;set;}=[];
    [JsonIgnore] public decimal? Rate=>Covered==0?null:100m*Read/Covered;
    [JsonIgnore] public decimal? Value=>Recent.Count>0?1000m*Recent.Values.Sum(v=>v.Output)/Recent.Values.Sum(v=>v.Millis):null;
    [JsonIgnore] public string? Basis=>Recent.Count==0?null:Recent.Values.Any(v=>v.Estimated)?"请求估算":"生成计时";

    internal void Add(Tokens tokens,long? duration,long? started,long at,long? estimate,long? ended)
    {
        if(tokens.Read is long read){Read+=read;Covered+=tokens.Input;}
        if(tokens.Output<=0 || duration is <100)return;
        var finish=ended??at;
        var length=duration??(estimate is >0?estimate.Value:started is long start && start>=0 && finish-start>=1000?finish-start:60000);
        Average.Add(tokens.Output,duration,started,at,1,estimate,ended);
        var first=finish-length;
        for(long m=(finish-1)/60000*60000,i=0;i<3 && m+60000>first;m-=60000,i++)
        {
            var elapsed=Math.Min(m+60000,finish)-Math.Max(m,first);
            Include(m,new((decimal)tokens.Output*elapsed/length,elapsed,duration==null));
        }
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
        foreach(var (minute,part) in value.Recent)Include(minute,part);
    }
}
