namespace Deck;

public static class Rules
{
    public static readonly string[] Sources = ["Claude Code", "Codex", "WorkBuddy", "DeepSeek Harness", "Zcode"];
    public static string Name(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 256 && !value.Any(char.IsControl)
        ? value.Trim() : throw new InvalidDataException("名称无效");
    public static string Currency(string value) => value is "CNY" or "USD" ? value : throw new InvalidDataException("币种无效");
    public static void Require(bool ok, string error = "输入无效") { if (!ok) throw new InvalidDataException(error); }
    public static string ModelId(string value)
    {
        var id=System.Text.RegularExpressions.Regex.Replace(Name(value).ToLowerInvariant(),@"[\s_\-]+","-").Trim('-');
        return id.Length==0?Name(value):id;
    }
    public static string Group(string name)
    {
        var n=ModelId(name).Split('/').Last();
        bool Family(string prefix)=>n==prefix || n.StartsWith(prefix+"-",StringComparison.Ordinal) ||
            n.StartsWith(prefix,StringComparison.Ordinal) && n.Length>prefix.Length && char.IsAsciiDigit(n[prefix.Length]);
        if(Family("gpt") || Family("codex") || Family("chatgpt") || Family("o1") || Family("o3") || Family("o4"))return "OpenAI";
        if(Family("claude"))return "Anthropic";
        if(Family("deepseek"))return "DeepSeek";
        if(Family("gemini") || Family("gemma"))return "Google";
        if(Family("grok"))return "xAI";
        if(Family("glm") || Family("chatglm") || Family("zhipu"))return "智谱";
        if(Family("kimi") || Family("moonshot"))return "月之暗面";
        if(Family("qwen") || Family("qwq") || Family("tongyi"))return "阿里巴巴";
        if(Family("minimax") || Family("mini-max") || Family("abab"))return "MiniMax";
        return "待分组";
    }
    public static string Activity(long elapsed) => elapsed >= 3600000 ? "已结束" : elapsed >= 480000 ? "冻结" : "活跃";
    public static DateTimeOffset Local(long ms, int offset) => DateTimeOffset.FromUnixTimeMilliseconds(ms).ToOffset(TimeSpan.FromMinutes(offset));
    public static string Day(long ms, int offset) => Local(ms, offset).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}

public record Tokens(long Input, long? Read, long? Write, long Output)
{
    public bool Valid => Input is >= 0 and <= 1000000000000 && Output is >= 0 and <= 1000000000000 && Read is not < 0 && Write is not < 0
        && (Read ?? 0) <= Input && (Write ?? 0) <= Input - (Read ?? 0) && Input + Output > 0;
}
public record Usage(string Key, string Session, string Model, long At, Tokens Tokens, long? Duration = null, bool Compact = false, long? Started = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Turn { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Response { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? EstimateMs { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? OutputEnd { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ProviderTag { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CredentialReference? Credential {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public bool RoutingUncertain { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool HasToolCall {get;init;}
}
public record Rates(decimal? Input, decimal? Read, decimal? Write, decimal? Output)
{
    public Rates Scale(decimal factor) => new(Input * factor, Read * factor, Write * factor, Output * factor);
    public bool Valid => new[] { Input, Read, Write, Output }.All(v => v is null or (>= 0 and <= 1000000));
}
public record Quote(string Currency, int Unit, Rates Prices, bool Final = false, long? Threshold = null, Rates? Above = null,
    int? StartMinute = null, int? EndMinute = null, Rates? Peak = null, int[]? Weekdays = null, int[]? Hours = null)
{
    public void Validate()
    {
        Rules.Currency(Currency);
        Rules.Require(Unit is 1 or 1000 or 1000000 && Prices.Valid && (Threshold == null ? Above == null : Threshold >= 0 && Above is { Valid: true })
            && (Peak == null || Peak.Valid), "请检查计价单位、阶梯阈值和单价");
        if (Weekdays != null || Hours != null)
        {
            Rules.Require(Peak != null && StartMinute == null && EndMinute == null &&
                Weekdays is {Length: >0 and <=7} && Weekdays.All(d=>d is >=1 and <=7) && Weekdays.Distinct().Count()==Weekdays.Length &&
                Hours is {Length: >0 and <=24} && Hours.All(h=>h is >=0 and <=23) && Hours.Distinct().Count()==Hours.Length,
                "请至少选择一天和一个小时");
        }
        else Rules.Require(Peak == null ? StartMinute == null && EndMinute == null :
            StartMinute is >= 0 and < 1440 && EndMinute is >= 0 and < 1440 && StartMinute != EndMinute, "请检查峰谷时段");
    }
    public decimal? Cost(Tokens tokens, decimal multiplier, int? minute = null, bool singleRequest = true, int? weekday = null) =>
        Breakdown(tokens, multiplier, minute, singleRequest, weekday)?.Sum();
    public decimal[]? Breakdown(Tokens tokens, decimal multiplier, int? minute = null, bool singleRequest = true, int? weekday = null)
    {
        if (!tokens.Valid || (Threshold != null && !singleRequest) || (Peak != null && minute == null)) return null;
        var rates = tokens.Input > Threshold ? Above! : Prices;
        if (Peak != null)
        {
            if (Weekdays != null && weekday == null) return null;
            bool match = Weekdays != null ? Weekdays.Contains(weekday!.Value) && Hours!.Contains(minute!.Value / 60)
                : StartMinute < EndMinute ? minute >= StartMinute && minute < EndMinute : minute >= StartMinute || minute < EndMinute;
            if (match) rates = Peak;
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
    public decimal? Rate => Covered == 0 ? null : 100m * Read / Covered;
    public decimal? Tps => Speed?.Value ?? (Duration == 0 ? null : 1000m * Timed / Duration);
    public string? Basis => Speed?.Basis ?? (Duration>0?"生成计时":null);
    public long? Fresh => CacheSamples != Count || Count == 0 ? null : Input - Read;
    public long Total => Input + Output;
    public void Add(Tokens t, long? duration, string? currency, decimal? amount, bool compact = false, int sign = 1)
    {
        if (t.Write is long written) { Written += sign * written; WriteSamples += sign; }
        Count += sign; Input += sign * t.Input; Output += sign * t.Output;
        if (t.Read is long read) { Read += sign * read; Covered += sign * t.Input; CacheSamples += sign; }
        if (duration >= 100 && t.Output > 0) { Timed += sign * t.Output; Duration += sign * duration.Value; Samples += sign; }
        if (compact) Compact += sign;
        if (amount == null || currency == null) Unknown += sign;
        else if (Count == Unknown) Cost.Clear();
        else Cost[currency] = Cost.GetValueOrDefault(currency) + sign * amount.Value;
    }
    public void Merge(Totals b)
    {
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
