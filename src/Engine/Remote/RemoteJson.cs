using System.Text.Json;
using System.Globalization;
using static Deck.Rules;
namespace Deck;

internal static class RemoteJson
{
    internal static string? Text(JsonElement row,string name)=>row.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
    internal static decimal? Money(JsonElement row,string key)=>row.TryGetProperty(key,out var field)&&field.ValueKind==JsonValueKind.Number&&field.TryGetDecimal(out var n)?n:null;
    internal static JsonElement Data(JsonElement result)
    {
        Require(result.TryGetProperty("success",out var success) && success.ValueKind==JsonValueKind.True,
            "站点拒绝查询，请检查账户授权或接口支持");
        return result.GetProperty("data");
    }
    internal static JsonElement SubData(JsonElement response)
    {
        Require(response.GetProperty("code").GetInt32()==0,"请核对 sub2api 账户访问令牌");
        return response.GetProperty("data");
    }
}
