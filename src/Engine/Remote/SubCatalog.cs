using System.Text.Json;
using static Deck.RemoteJson;
using static Deck.Rules;

namespace Deck;

internal sealed partial class SiteCatalogParser
{
    internal void SubPage(JsonElement channels)
    {
        Require(channels.ValueKind==JsonValueKind.Array,"站点未提供可用渠道");
        foreach(var channel in channels.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            if(channel.ValueKind!=JsonValueKind.Object){invalid++;continue;}
            var channelName=Label(channel,"name");
            void Section(JsonElement platform)
            {
                if(platform.ValueKind!=JsonValueKind.Object){invalid++;return;}
                var source=Label(platform,"platform");
                var label=string.Join(" / ",new[]{channelName,source}.Where(s=>s!=null));
                if(!platform.TryGetProperty("supported_models",out var models) && !platform.TryGetProperty("models",out models))return;
                if(models.ValueKind!=JsonValueKind.Array){invalid++;return;}
                var groupPeak=platform.TryGetProperty("groups",out var groups) && groups.ValueKind==JsonValueKind.Array &&
                    groups.EnumerateArray().Any(g=>g.ValueKind==JsonValueKind.Object && g.TryGetProperty("peak_rate_enabled",out var enabled) && enabled.ValueKind==JsonValueKind.True);
                foreach(var model in models.EnumerateArray())
                {
                    if(model.ValueKind!=JsonValueKind.Object){invalid++;continue;}
                    var key=Present(model,"name")?"name":"model_name";
                    var company=Label(model,"vendor_name")??Label(model,"owned_by");
                    if(company==null && Text(model,key) is string raw && !string.IsNullOrWhiteSpace(raw) && raw.Length<=256 && !raw.Any(char.IsControl))
                    {
                        var family=Group(raw);
                        company=family=="待分组"?Label(platform,"name")??source:family;
                    }
                    Add(model,key,m=>SubPrice(m,groupPeak),company,label.Length>0?label:null);
                }
            }
            // Older deployments place supported_models directly on the channel.
            Section(channel);
            if(!channel.TryGetProperty("platforms",out var platforms))continue;
            if(platforms.ValueKind==JsonValueKind.Array)
                foreach(var platform in platforms.EnumerateArray())Section(platform);
            else if(platforms.ValueKind==JsonValueKind.Object)
                foreach(var property in platforms.EnumerateObject())Section(property.Value);
        }
    }

    static Rates TokenRates(JsonElement item,HashSet<string> warnings,Rates? basis=null)
    {
        decimal? Price(string key,decimal? inherited)
        {
            if(Number(item,key+"_price") is decimal price)return price*1000000m;
            if(Number(item,key+"_multiplier") is not decimal multiplier)return inherited;
            Require(multiplier>0 && inherited!=null,"分档倍率缺少对应基础价");
            return inherited*multiplier;
        }
        var rates=new Rates(Price("input",basis?.Input),Price("cache_read",basis?.Read),
            Price("cache_write",basis?.Write),Price("output",basis?.Output));
        foreach(var key in new[]{"cache_write_1h_price","cache_write_12h_price"})
            if(Number(item,key) is decimal timed && timed*1000000m!=(rates.Write??0))
                warnings.Add("仅普通缓存创建价，未含长效缓存差价");
        return rates;
    }

    static long? Boundary(JsonElement interval,string key)
    {
        if(Number(interval,key) is not decimal n)return null;
        Require(n==decimal.Truncate(n) && n<=1000000000000,"阶梯边界无效");
        return (long)n;
    }

    static Quote SubTiers(JsonElement price,HashSet<string> warnings)
    {
        var basis=TokenRates(price,warnings);
        var first=basis;
        var steps=new List<PriceStep>();
        if(NonEmpty(price,"intervals"))
        {
            var intervals=price.GetProperty("intervals");
            Require(intervals.ValueKind==JsonValueKind.Array && intervals.GetArrayLength()<=32,"请核对阶梯数量或区间格式");
            Require(!intervals.EnumerateArray().Any(row=>Number(row,"per_request_price") is >0),"区间含按次价格，请手动核对");
            var ranges=intervals.EnumerateArray().Select(row=>(
                Min:Boundary(row,"min_tokens")??throw new InvalidDataException("缺少阶梯下限"),
                Max:Boundary(row,"max_tokens"),Prices:TokenRates(row,warnings,basis))).OrderBy(r=>r.Min).ToArray();
            long? end=0;
            Rates current=basis;
            void Set(long limit,Rates next)
            {
                if(limit==0)first=next;
                else if(current!=next)steps.Add(new(limit,next));
                current=next;
            }
            foreach(var range in ranges)
            {
                Require(range.Min>=end && (range.Max==null || range.Max>range.Min),"阶梯重叠或上下限无效");
                if(range.Min>end)Set(end!.Value,basis);
                Set(range.Min,range.Prices);
                end=range.Max;
            }
            if(end!=null)Set(end.Value,basis);
        }
        return Tiered(first,steps);
    }

    SiteModel SubPrice(JsonElement model,bool groupPeak)
    {
        var price=model.TryGetProperty("pricing",out var p)?p:model;
        if(price.ValueKind!=JsonValueKind.Object || !Present(price,"input_price") && !NonEmpty(price,"intervals"))
            return new("",null,"未提供原价");
        if(Text(price,"billing_mode") is not (null or "" or "token") || Number(price,"per_request_price") is >0)
            return new("",null,"非按 Token 计费或类型未知");
        var warnings=new HashSet<string>();
        if(NonEmpty(price,"reasoning_effort_multipliers") && price.GetProperty("reasoning_effort_multipliers")
            .EnumerateObject().Any(v=>Number(price.GetProperty("reasoning_effort_multipliers"),v.Name)!=1))
            warnings.Add("仅标准原价，未含独立推理倍率");
        var quote=SubTiers(price,warnings);
        if(NonEmpty(price,"time_pricing"))
            quote=SiteSchedule.FromPeriods(quote,price.GetProperty("time_pricing"),offset);
        var review=warnings.Count>0;
        if(groupPeak)warnings.Add("分组峰谷倍率不计入模型原价");
        return new("",quote,warnings.Count>0?string.Join(" · ",warnings):null,Review:review);
    }
}
