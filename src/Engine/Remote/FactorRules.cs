using static Deck.RemoteJson;
using System.Text.Json;
using System.Net.Http.Headers;
using System.Globalization;
using static Deck.Rules;

namespace Deck;

internal static class FactorRules
{
    internal static bool FixedRate(JsonElement field,out decimal ratio)
    {
        ratio=0;
        return (field.ValueKind==JsonValueKind.Number ? field.TryGetDecimal(out ratio) :
            field.ValueKind==JsonValueKind.String && decimal.TryParse(field.GetString(),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out ratio))
            && ratio is >0 and <=10000;
    }
    internal static SiteRatio[] ParseSubGroups(JsonElement rows,JsonElement rates)
    {
        Require(rates.ValueKind is JsonValueKind.Null or JsonValueKind.Object);
        if(rates.ValueKind==JsonValueKind.Object)
        {
            var seen=new HashSet<string>();
            foreach(var rate in rates.EnumerateObject())Require(seen.Add(rate.Name),"站点返回重复倍率");
        }
        var result=new List<SiteRatio>();
        foreach(var row in rows.EnumerateArray())
        {
            if(row.TryGetProperty("peak_rate_enabled",out var peak) && peak.GetBoolean() ||
                Text(row,"subscription_type")=="subscription" || Text(row,"status") is string status && status!="active")continue;
            var id=row.GetProperty("id").GetInt64();
            var value=rates.ValueKind==JsonValueKind.Object && rates.TryGetProperty(id.ToString(CultureInfo.InvariantCulture),out var custom) &&
                custom.ValueKind!=JsonValueKind.Null ?custom:row.GetProperty("rate_multiplier");
            if(id>0 && FixedRate(value,out var ratio))
                result.Add(new(Name(row.GetProperty("name").GetString()),ratio,id));
        }
        Require(result.Count>0 && result.DistinctBy(r=>r.Group).Count()==result.Count && result.DistinctBy(r=>r.Id).Count()==result.Count,
            "没有唯一的固定分组倍率，峰谷价请手动填写");
        return result.ToArray();
    }
    internal static long? SubGroupId(JsonElement item)
    {
        if(Text(item,"status")!="active")return null;
        var nested=item.TryGetProperty("group",out var obj) && obj.ValueKind==JsonValueKind.Object;
        var gid=item.TryGetProperty("group_id",out var field) && field.ValueKind==JsonValueKind.Number?
            field.GetInt64():nested?obj.GetProperty("id").GetInt64():0;
        if(nested && (obj.GetProperty("id").GetInt64()!=gid || Text(obj,"subscription_type")=="subscription" ||
            obj.TryGetProperty("peak_rate_enabled",out var peak) && peak.GetBoolean()))return null;
        return gid>0?gid:null;
    }
    internal static SiteToken MaskedToken(JsonElement item,string group)
    {
        var number=item.GetProperty("id").GetInt64();
        Require(number is >0 and <=9007199254740991,"密钥编号无效");
        var name=Text(item,"name");
        var key=Text(item,"key")??Text(item,"masked_key")??Text(item,"key_masked");
        var mask=RemoteClient.MaskKey(key);
        if(!string.IsNullOrEmpty(key))name=name?.Replace(key,mask,StringComparison.Ordinal);
        return new(number,string.IsNullOrWhiteSpace(name)?"未命名":Name(name),mask,group);
    }
    internal static SiteRatio VerifyRatio(FactorLink link,SiteToken? token,SiteRatio[] groups)
    {
        Require(token!=null && token.Id==link.TokenId,"密钥已失效或不再使用固定分组");
        if(link.TokenMask?.Contains('…')==true)Require(link.TokenMask==token!.Mask,"密钥掩码已变化，请重新关联");
        return groups.SingleOrDefault(x=>x.Group==token!.Group)
            ?? throw new InvalidDataException("未找到对应的固定倍率分组");
    }
}
