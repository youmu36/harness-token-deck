namespace Deck;

public record Rates(decimal? Input, decimal? Read, decimal? Write, decimal? Output)
{
    public Rates Scale(decimal factor) => new(Input * factor, Read * factor, Write * factor, Output * factor);
    public bool Valid => new[] { Input, Read, Write, Output }.All(v => v is null or (>= 0 and <= 1000000));
}
public record PriceStep(long Threshold,Rates Prices);
public record Quote(string Currency, int Unit, Rates Prices, bool Final = false, long? Threshold = null, Rates? Above = null,
    int? StartMinute = null, int? EndMinute = null, Rates? Peak = null, int[]? Weekdays = null, int[]? Hours = null)
{
    // The first break uses the original Threshold/Above fields for existing ledgers.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PriceStep[]? Additional {get;init;}

    // A model-wide time multiplier applies to the matching tier, unlike a fixed peak price.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public decimal? PeakFactor {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Scheduled=>Peak!=null || PeakFactor!=null;

    public bool SameAs(Quote other) =>
        (this with {Additional=null,Hours=null,Weekdays=null})==(other with {Additional=null,Hours=null,Weekdays=null}) &&
        (Additional??[]).SequenceEqual(other.Additional??[]) &&
        (Weekdays??[]).SequenceEqual(other.Weekdays??[]) && (Hours??[]).SequenceEqual(other.Hours??[]);

    public void Validate()
    {
        Rules.Currency(Currency);
        Rules.Require(Unit is 1 or 1000 or 1000000 && Prices.Valid && (Threshold == null ? Above == null : Threshold >= 0 && Above is { Valid: true })
            && (Peak == null || Peak.Valid), "请检查计价单位、阶梯阈值和单价");
        if(PeakFactor is decimal factor)
            Rules.Require(Peak==null && factor is >=0 and <=10000 && Prices.Scale(factor).Valid &&
                Above?.Scale(factor).Valid!=false && (Additional==null || Additional.All(s=>s.Prices.Scale(factor).Valid)),
                "请检查分时倍率与各档单价");
        if(Additional!=null)
        {
            Rules.Require(Threshold!=null && Additional.Length<=30,"请检查阶梯数量和基础价上限");
            var last=Threshold;
            foreach(var step in Additional)
            {
                Rules.Require(step.Threshold>last && step.Threshold<=1000000000000 && step.Prices is {Valid:true},"阶梯上限应依次递增，单价需在范围内");
                last=step.Threshold;
            }
        }
        if (Weekdays != null || Hours != null)
        {
            Rules.Require(Scheduled && StartMinute == null && EndMinute == null &&
                Weekdays is {Length: >0 and <=7} && Weekdays.All(d=>d is >=1 and <=7) && Weekdays.Distinct().Count()==Weekdays.Length &&
                Hours is {Length: >0 and <=24} && Hours.All(h=>h is >=0 and <=23) && Hours.Distinct().Count()==Hours.Length,
                "请至少选择一天和一个小时");
        }
        else Rules.Require(!Scheduled ? StartMinute == null && EndMinute == null :
            StartMinute is >= 0 and < 1440 && EndMinute is >= 0 and < 1440 && StartMinute != EndMinute, "请检查峰谷时段");
    }
    public decimal? Cost(Tokens tokens, decimal multiplier, int? minute = null, bool singleRequest = true, int? weekday = null) =>
        Breakdown(tokens, multiplier, minute, singleRequest, weekday)?.Sum();
    public decimal[]? Breakdown(Tokens tokens, decimal multiplier, int? minute = null, bool singleRequest = true, int? weekday = null)
    {
        if (!tokens.Valid || (Threshold != null && !singleRequest) || (Scheduled && minute == null)) return null;
        var rates = tokens.Input > Threshold ? Above! : Prices;
        if (Additional!=null)
            foreach(var step in Additional)
            {
                if(tokens.Input<=step.Threshold)break;
                rates=step.Prices;
            }
        if (Scheduled)
        {
            if (Weekdays != null && weekday == null) return null;
            bool match = Weekdays != null ? Weekdays.Contains(weekday!.Value) && Hours!.Contains(minute!.Value / 60)
                : StartMinute < EndMinute ? minute >= StartMinute && minute < EndMinute : minute >= StartMinute || minute < EndMinute;
            if (match) rates = PeakFactor is decimal scale?rates.Scale(scale):Peak!;
        }
        if (!Final) rates = rates.Scale(multiplier);
        var (i, r, w, o) = tokens;
        var ordinary = i - (r ?? 0) - (w ?? 0);
        if (ordinary > 0 && (r == null && rates.Read != rates.Input || w == null && rates.Write != rates.Input)) return null;
        static decimal? Part(long count, decimal? rate) => count == 0 ? 0 : count * rate;
        decimal?[] parts = [Part(ordinary, rates.Input), Part(r ?? 0, rates.Read), Part(w ?? 0, rates.Write), Part(o, rates.Output)];
        return parts.Any(p => p == null) ? null : parts.Select(p => p!.Value / Unit).ToArray();
    }
}
