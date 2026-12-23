namespace Deck;

public static class Rules
{
    public static readonly string[] Sources = Deck.Sources.SourceCatalog.All.Select(s => s.Name).ToArray();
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
