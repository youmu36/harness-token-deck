using static Deck.RemoteJson;
using System.Globalization;
using System.Text.Json;
using static Deck.Rules;

namespace Deck;

internal sealed partial class SiteCatalogParser(CancellationToken ct,int offset=480)
{
    readonly Dictionary<string,List<SiteModel>> list=new(StringComparer.Ordinal);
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
    void Add(JsonElement item,string key,Func<JsonElement,SiteModel> parse,string? company=null,string? channel=null)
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
            model.Quote?.Validate();
        }
        catch(InvalidDataException ex){model=new(name,null,ex.Message);}
        catch(Exception ex) when(ex is OverflowException or InvalidOperationException or FormatException)
        {
            model=new(name,null,"价格字段无效");
        }
        model=model with {Company=company,Channel=channel};
        if(!list.TryGetValue(name,out var offers))list[name]=offers=[];
        // Missing pricing on one platform must not invalidate a published offer elsewhere.
        if(model.Quote==null)
        {
            if(offers.Count==0)offers.Add(model);
            return;
        }
        if(offers.Count==1 && offers[0].Quote==null)offers.Clear();
        var identical=offers.FindIndex(o=>o.Quote!.SameAs(model.Quote));
        if(identical>=0)
        {
            if(model.Review && !offers[identical].Review)offers[identical]=model;
            return;
        }
        if(offers.Count>=32)throw new InvalidDataException("同名模型的渠道报价过多，请核对站点");
        offers.Add(model);
    }

    internal SiteCatalog NewApi(JsonElement response,decimal scale)
    {
        var rows=Data(response);
        Require(rows.ValueKind==JsonValueKind.Array,"站点未提供模型价格列表");
        SiteModel Parse(JsonElement m)
        {
            if(NonEmpty(m,"billing_plugin_variants") && !(m.TryGetProperty("ordinary_pricing",out var ordinary) && ordinary.ValueKind==JsonValueKind.True))
                return new("",null,"不同插件使用独立计价，请手动核对");
            if(Number(m,"quota_type") is >0)return new("",null,"非按 Token 计费或类型未知");
            if(Text(m,"billing_expr") is {Length:>0} expression && Text(m,"billing_mode") is null or "" or "tiered_expr")
                return TokenExpression.Read(expression,offset);
            if(Number(m,"quota_type")!=0)return new("",null,"非按 Token 计费或类型未知");
            if(NonEmpty(m,"billing_expr") || NonEmpty(m,"billing_mode") && Text(m,"billing_mode")!="ratio")
                return new("",null,"缺少可识别的计价规则");
            if(Number(m,"model_ratio") is not decimal ratio || Number(m,"completion_ratio") is not decimal output)
                return new("",null,"缺少输入或输出倍率");
            decimal input=ratio*1000000m/scale;
            var read=Number(m,"cache_ratio");
            var write=Number(m,"create_cache_ratio")??Number(m,"cache_creation_ratio");
            return new("",new("USD",1000000,new(input,input*read,input*write,input*output)));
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

    internal SiteCatalog Finish()
    {
        Require(list.Count>0,"没有可读取的模型，请检查站点是否开放模型定价");
        var result=new List<SiteModel>();
        foreach(var offers in list.Values)
        {
            if(offers.Count==1)result.Add(offers[0]);
            else if(offers.All(o=>o.Channel!=null) && offers.DistinctBy(o=>o.Channel).Count()==offers.Count)
                result.AddRange(offers);
            else result.Add(new(offers[0].Name,null,"同名模型报价不一致，无法区分渠道",offers[0].Company));
        }
        return new(result.ToArray(),invalid);
    }

    internal static Quote Tiered(Rates first,List<PriceStep> steps)
    {
        Require(first is {Input:not null,Output:not null} && steps.All(s=>s.Prices is {Input:not null,Output:not null}),"缺少输入或输出原价");
        var split=steps.FirstOrDefault();
        return new Quote("USD",1000000,first,Threshold:split?.Threshold,Above:split?.Prices)
        {
            Additional=steps.Count>1?steps.Skip(1).ToArray():null
        };
    }
}
