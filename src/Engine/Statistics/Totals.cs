namespace Deck;

public sealed class Totals
{
    public long Count { get; set; }
    public long Input { get; set; }
    public long Output { get; set; }
    public long Read { get; set; }
    public long Covered { get; set; }
    public long CacheSamples { get; set; }
    public long Written { get; set; }
    public long WriteSamples { get; set; }
    public decimal[] Components { get; set; } = new decimal[4];
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Speed? Speed {get;set;}
    public long Timed { get; set; }
    public long Duration { get; set; }
    public long Samples { get; set; }
    // Only persisted buckets maintain this subset. It is distinct from total usage.
    public Totals? Priced { get; set; }
    public long Unknown { get; set; }
    public long Compact { get; set; }
    // Old published rows lack this evidence. Zero classified requests never implies zero incidents.
    public long Classified {get;set;}
    public long Breaks {get;set;}
    public long LargeMisses {get;set;}
    internal static int Warning(Tokens t,bool compact)
    {
        if(compact)return 4;
        if(t is not {Input:>=50000,Read:long read})return 0;
        return read*10<t.Input?1:t.Input-read>=50000?2:0;
    }
    internal void Classify(Tokens tokens,bool compact,int sign)
    {
        if(tokens.Read==null && !compact)return;
        Classified+=sign;
        switch(Warning(tokens,compact)){case 1:Breaks+=sign;break;case 2:LargeMisses+=sign;break;}
    }
    public Dictionary<string, decimal> Cost { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore] internal bool AdditiveOnly {get;set;}
    public decimal? Rate => AdditiveOnly || Covered == 0 ? null : 100m * Read / Covered;
    public decimal? Tps => AdditiveOnly?null:Speed?.Value ?? (Duration == 0 ? null : 1000m * Timed / Duration);
    public string? Basis => AdditiveOnly?null:Speed?.Basis ?? (Duration>0?"生成计时":null);
    public long? Fresh => CacheSamples != Count || Count == 0 ? null : Input - Read;
    public long Total => Input + Output;
    public void Add(Tokens t, long? duration, string? currency, decimal? amount, bool compact = false, int sign = 1)
    {
        if (t.Write is long written) { Written += sign * written; WriteSamples += sign; }
        Count += sign; Input += sign * t.Input; Output += sign * t.Output;
        if (t.Read is long read) { Read += sign * read; Covered += sign * t.Input; CacheSamples += sign; }
        AddTiming(t.Output,duration,sign);
        if (compact) Compact += sign;
        if (amount == null || currency == null) Unknown += sign;
        else if (Count == Unknown) Cost.Clear();
        else Cost[currency] = Cost.GetValueOrDefault(currency) + sign * amount.Value;
    }
    internal void AddTiming(long output,long? duration,int sign)
    {
        if(duration>=100 && output>0){Timed+=sign*output;Duration+=sign*duration.Value;Samples+=sign;}
    }
    public void Merge(Totals b)
    {
        AdditiveOnly|=b.AdditiveOnly;
        Classified+=b.Classified;Breaks+=b.Breaks;LargeMisses+=b.LargeMisses;
        if (Speed!=null || b.Speed!=null) (Speed??=Deck.Speed.Legacy(this)).Merge(b.Speed??Deck.Speed.Legacy(b));
        if (b.Priced != null) (Priced ??= new()).Merge(b.Priced);
        for (int i = 0; i < Components.Length; i++) Components[i] += b.Components[i];
        Written += b.Written; WriteSamples += b.WriteSamples;
        Count += b.Count; Input += b.Input; Output += b.Output; Read += b.Read; Covered += b.Covered; CacheSamples += b.CacheSamples;
        Timed += b.Timed; Duration += b.Duration; Samples += b.Samples; Unknown += b.Unknown; Compact += b.Compact;
        foreach (var (key, amount) in b.Cost) Cost[key] = Cost.GetValueOrDefault(key) + amount;
    }
}
