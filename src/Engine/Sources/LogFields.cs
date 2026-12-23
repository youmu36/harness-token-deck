using System.Text.Json;
using System.Globalization;
using J = System.Text.Json.JsonElement;

namespace Deck.Sources;

internal static class Fields
{
    public static J Get(this J j, string k) => j.ValueKind == JsonValueKind.Object && j.TryGetProperty(k, out var v) ? v : default;
    public static string? Text(this J j, string k) => j.Get(k) is { ValueKind: JsonValueKind.String } v ? Rules.Name(v.GetString()) : null;
    public static long? Number(this J j, string k) => j.Get(k) switch
    {
        { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
        { ValueKind: JsonValueKind.Number } v when v.TryGetInt64(out var n) && n >= 0 && n < 9007199254740992 => n,
        _ => throw new InvalidDataException()
    };
    public static long Time(this J j, string k = "timestamp")
    {
        if (j.Text(k) is not string s) return j.Number(k) ?? throw new InvalidDataException();
        if (!(s.EndsWith('Z') || s.Length >= 6 && (s[^6] is '+' or '-') && s[^3] == ':') ||
            !DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) throw new InvalidDataException();
        return d.ToUnixTimeMilliseconds();
    }
    public static long? OptionalTime(this J j,string name) =>
        j.Get(name) is { ValueKind:JsonValueKind.Number } v && v.TryGetInt64(out long n) && n is >=0 and <253402214400000 ? n : null;
    static readonly string[] ProviderFields=["provider_id","providerId","model_provider","model_provider_id","modelProvider","provider"];
    public static string? Provider(this J j)
    {
        string? found=null;
        foreach(var name in ProviderFields)
        {
            var value=j.Get(name);
            if(value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)continue;
            string? tag=value.ValueKind switch
            {
                JsonValueKind.String=>ProviderId.Clean(value.GetString()),
                JsonValueKind.Number when value.TryGetInt64(out long n)=>n.ToString(CultureInfo.InvariantCulture),
                _=>ProviderId.Invalid
            };
            if(found!=null && found!=tag)return ProviderId.Invalid;
            found=tag;
        }
        return found;
    }
    public static string? ConsistentProvider(this J j,J other)
    {
        var first=j.Provider();
        var second=other.Provider();
        return first==null?second:second==null || first==second?first:ProviderId.Invalid;
    }
    // Only explicit numeric API-key record IDs. A provider name, requestId or model is never a credential.
    public static CredentialReference? Reference(this J j,string? tag)
    {
        if(tag==null || tag==ProviderId.Invalid || ProviderId.Clean(tag)!=tag)return null;
        var first=j.OptionalTime("api_key_id");var second=j.OptionalTime("apiKeyId");
        if(first!=null && second!=null && first!=second)return null;
        return (first??second) is long n && n>0?new(tag,n):null;
    }
    public static string Id(params object?[] parts) => parts.Any(p => p == null) ? throw new InvalidDataException() : JsonSerializer.Serialize(parts);
}

internal static class JsonKind { public static bool IsObject(this J j) => j.ValueKind == JsonValueKind.Object; }
