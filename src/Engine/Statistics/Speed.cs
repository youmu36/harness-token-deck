using System.Text.Json.Serialization;
namespace Deck;

// Preserve old occupied-minute buckets. New estimates travel with the fact across repricing.
public sealed class Speed
{
    public long Output {get;set;}
    public long Millis {get;set;}
    public long Samples {get;set;}
    public long ApproxOutput {get;set;}
    public long ApproxMillis {get;set;}
    public long ApproxSamples {get;set;}
    public long Untimed {get;set;}
    public long Minutes {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<int,int>? Slots {get;set;}
    [JsonIgnore] public long Time=>Millis+ApproxMillis+Minutes*60000;
    [JsonIgnore] public decimal? Value=>Time>0?1000m*(Output+ApproxOutput+Untimed)/Time:null;
    [JsonIgnore] public long Count=>Samples+ApproxSamples+Minutes;
    [JsonIgnore] public string? Basis=>Minutes>0?"粗估":ApproxMillis>0?"请求估算":Millis>0?"生成计时":null;

    public void Add(long output,long? duration,long? start,long at,int sign=1,long? estimate=null,long? outputEnd=null)
    {
        if(output<=0)return;
        if(duration is long elapsed)
        {
            if(elapsed<100)return;
            Output+=sign*output;Millis+=sign*elapsed;Samples+=sign;
        }
        else if(estimate is >0)
        {
            ApproxOutput+=sign*output;ApproxMillis+=sign*estimate.Value;ApproxSamples+=sign;
        }
        else if(start is long first && first>=0 && (outputEnd??at)-first>=1000)
        {
            ApproxOutput+=sign*output;ApproxMillis+=sign*((outputEnd??at)-first);ApproxSamples+=sign;
        }
        else
        {
            var minute=(int)(at/60000);
            Slots??=[];
            var n=Slots.GetValueOrDefault(minute);
            if(n==0 && sign<0)return;
            Untimed+=sign*output;
            // Merged hours retain their minute counts without retaining their per-minute slots.
            if(n==0)Minutes++;
            if(n+sign==0){Slots.Remove(minute);Minutes--;}
            else Slots[minute]=n+sign;
        }
    }
    public void Merge(Speed value)
    {
        Millis+=value.Millis;Output+=value.Output;Samples+=value.Samples;
        ApproxOutput+=value.ApproxOutput;ApproxMillis+=value.ApproxMillis;ApproxSamples+=value.ApproxSamples;
        Untimed+=value.Untimed;Minutes+=value.Minutes;
    }
    public static Speed Legacy(Totals t)=>new(){Millis=t.Duration,Output=t.Timed,Samples=t.Samples};
}
