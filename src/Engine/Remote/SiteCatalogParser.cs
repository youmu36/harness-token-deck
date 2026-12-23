using static Deck.RemoteJson;
using System.Globalization;
using System.Text.Json;
using static Deck.Rules;

namespace Deck;

internal sealed class SiteCatalogParser(CancellationToken ct)
{
    readonly Dictionary<string,SiteModel> list=new Dictionary<string,SiteModel>(StringComparer.Ordinal);
    int invalid=0;
    static bool Present(JsonElement item,string key) =>
        item.TryGetProperty(key,out var field) && field.ValueKind!=JsonValueKind.Null;
    static bool NonEmpty(JsonElement item,string key) =>
        item.TryGetProperty(key,out var field) && field.ValueKind switch
        {
            JsonValueKind.Null=>false,
            JsonValueKind.String=>!string.IsNullOrWhiteSpace(field.GetString()),
            JsonValueKind.Array=>field.GetArrayLength()>0,
            JsonValueKind.Object=>field.EnumerateObject().Any(),
            _=>true
        };
    internal static decimal? Number(JsonElement item,string key)
    {
        if(!Present(item,key))return null;
        var v=item.GetProperty(key);
        decimal n;
        bool valid=v.ValueKind==JsonValueKind.Number ? v.TryGetDecimal(out n) :
            decimal.TryParse(v.ValueKind==JsonValueKind.String?v.GetString():null,NumberStyles.Float,CultureInfo.InvariantCulture,out n);
        Require(valid && n>=0,"价格字段无效");
        return n;
    }
    static string? Label(JsonElement row,string key)
    {
        if(row.ValueKind!=JsonValueKind.Object || !row.TryGetProperty(key,out var value) || value.ValueKind!=JsonValueKind.String)return null;
        var name=value.GetString()?.Trim();
        return name is {Length:>0 and <=80} && !name.Any(char.IsControl)?name:null;
    }
    void Add(JsonElement item,string key,Func<JsonElement,SiteModel> parse,string? company=null)
    {
        ct.ThrowIfCancellationRequested();
        if(item.ValueKind!=JsonValueKind.Object || !item.TryGetProperty(key,out var field) ||
            field.ValueKind!=JsonValueKind.String || field.GetString() is not string raw ||
            string.IsNullOrWhiteSpace(raw) || raw.Length>256 || raw.Any(char.IsControl))
        {
            invalid++;
            return;
        }
        var name=ModelId(raw);
        SiteModel model;
        try
        {
            model=parse(item) with {Name=name};
            if(model.Prices is {Valid:false}) model=new(name,null,"单价超出范围");
        }
        catch(Exception ex) when(ex is OverflowException or InvalidDataException or InvalidOperationException)
        {
            model=new(name,null,"价格字段无效");
        }
        model=model with {Company=company};
        // Different channel prices cannot be collapsed into one model-pool entry.
        if(list.TryGetValue(name,out var prior) && (prior.Prices!=model.Prices || prior.Issue!=model.Issue))model=new(name,null,"同名模型报价不一致",prior.Company);
        list[name]=model;
    }

    internal SiteCatalog NewApi(JsonElement response,decimal scale)
    {
        var rows=Data(response);
        Require(rows.ValueKind==JsonValueKind.Array,"站点未提供模型价格列表");
        SiteModel Parse(JsonElement m)
        {
            if(Number(m,"quota_type")!=0)return new("",null,"非按 Token 计费或类型未知");
            if(NonEmpty(m,"billing_expr") || NonEmpty(m,"billing_plugin_variants") ||
                NonEmpty(m,"billing_mode") && m.GetProperty("billing_mode").GetString()!="ratio")
                return new("",null,"特殊计价，请手动录入");
            if(Number(m,"model_ratio") is not decimal ratio || Number(m,"completion_ratio") is not decimal output)
                return new("",null,"缺少输入或输出倍率");
            decimal input=ratio*1000000m/scale;
            var read=Number(m,"cache_ratio");
            var write=Number(m,"create_cache_ratio")??Number(m,"cache_creation_ratio");
            return new("",new(input,input*read,input*write,input*output));
        }
        var vendors=new Dictionary<string,string>();
        if(response.TryGetProperty("vendors",out var listOfVendors) && listOfVendors.ValueKind==JsonValueKind.Array)
            foreach(var vendor in listOfVendors.EnumerateArray())
                if(Label(vendor,"name") is string label && vendor.TryGetProperty("id",out var id))vendors[id.ToString()]=label;
        foreach(var item in rows.EnumerateArray())
        {
            var company=Label(item,"vendor_name")??Label(item,"owned_by");
            if(company==null && item.ValueKind==JsonValueKind.Object && item.TryGetProperty("vendor_id",out var id))company=vendors.GetValueOrDefault(id.ToString());
            Add(item,"model_name",Parse,company);
        }
        return Finish();
    }

    internal SiteCatalog SubApi(JsonElement channels)
    {
        Require(channels.ValueKind==JsonValueKind.Array,"站点未提供可用渠道");
        SiteModel Parse(JsonElement m)
        {
            if(!Present(m,"pricing"))return new("",null,"未提供原价");
            var p=m.GetProperty("pricing");
            if(!Present(p,"billing_mode") || p.GetProperty("billing_mode").GetString()!="token")
                return new("",null,"非按 Token 计费或类型未知");
            if(NonEmpty(p,"intervals") || NonEmpty(p,"reasoning_effort_multipliers") ||
                Present(p,"cache_write_1h_price") || Present(p,"cache_write_12h_price"))
                return new("",null,"特殊计价，请手动录入");
            var r=new Rates(Number(p,"input_price"),Number(p,"cache_read_price"),
                Number(p,"cache_write_price"),Number(p,"output_price"));
            if(r.Input==null || r.Output==null)return new("",null,"缺少输入或输出原价");
            return new("",r.Scale(1000000m));
        }
        foreach(var channel in channels.EnumerateArray())
            foreach(var platform in channel.GetProperty("platforms").EnumerateArray())
                foreach(var model in platform.GetProperty("supported_models").EnumerateArray())
                    Add(model,"name",Parse,Label(platform,"name")??Label(platform,"platform"));
        return Finish();
    }

    SiteCatalog Finish()
    {
        Require(list.Count>0,"没有可读取的模型，请检查站点是否开放模型定价");
        return new(list.Values.ToArray(),invalid);
    }
}
