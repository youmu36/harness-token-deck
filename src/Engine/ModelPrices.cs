using System.Globalization;
using System.Text.Json;
using static Deck.Rules;

namespace Deck;

public record SiteModel(string Name, Rates? Prices, string? Issue=null,string? Company=null);
public record SiteCatalog(SiteModel[] Models,int Invalid);
public record PriceChange(string Name,string Category,Quote? Before,Quote? After,string Status,string? Note)
{
    public string Company {get;init;}="";
    public bool Safe => Status is "新增" or "补价";
    public bool Selectable => Safe || Status=="更新";
}
public record PricePreview(string Id,string Provider,string Binding,PriceChange[] Rows,int Invalid);
public record ImportResult(int Added,int Filled,int Updated,int Skipped);

public sealed partial class RemoteClient
{
    // A pasted URL always starts an anonymous request. Do not borrow credentials even on the same host.
    public static Binding PublicPrices(string address)
    {
        Require(Uri.TryCreate(address.Trim(),UriKind.Absolute,out var uri) && uri.Scheme=="https" &&
            uri.UserInfo=="" && uri.Query=="" && address.Length<=2048,
            "请填写 HTTPS 地址，不要包含账号、密码或查询参数");
        var path=uri!.AbsolutePath.TrimEnd('/');
        foreach(var suffix in new[]{"/api/pricing","/pricing","/v1","/api"})
            if(path.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))
            {
                path=path[..^suffix.Length];break;
            }
        return new("public","","New API",uri.GetLeftPart(UriPartial.Authority)+path+"/",null,"USD");
    }
    // This path is invoked by an explicit import action only. Never read group ratios here.
    public async Task<SiteCatalog> ModelPrices(Binding account,CancellationToken cancel)
    {
        Require(account.Kind is "New API" or "sub2api 账户" && account.Currency=="USD","此账户不支持读取模型原价");
        using var timeout=TimeoutFor(cancel);
        var ct=timeout.Token;
        const int limit=8*1024*1024;
        var list=new Dictionary<string,SiteModel>(StringComparer.Ordinal);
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
        static decimal? Number(JsonElement item,string key)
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
        if(account.Kind=="New API")
        {
            var anonymous=account.Id=="public";
            var status=Data(await Read(account,"api/status",false,ct));
            decimal scale=Number(status,"quota_per_unit")??0;
            Require(scale>0,"无法确定站点额度单位，未导入价格");
            var response=await Read(account,"api/pricing",!anonymous,ct,limit);
            if(anonymous && response.TryGetProperty("success",out var ok) && ok.ValueKind==JsonValueKind.False)
                throw new InvalidDataException("站点未开放公开报价。若需要登录，请绑定账户并清空网址后重试");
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
        }
        else
        {
            var channels=SubData(await Read(account,"/api/v1/channels/available",true,ct,limit));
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
        }
        Require(list.Count>0,"没有可读取的模型，请检查站点是否开放模型定价");
        return new(list.Values.ToArray(),invalid);
    }
}

public sealed partial class Ledger
{
    public PricePreview PreviewPrices(Binding account,SiteCatalog catalog,CancellationToken cancel=default)
    {
        lock(gate)
        {
            Require(account.Id=="public" || LookupSite(account.Provider).Id==account.Id,"远程账户已更换，请重新读取");
            var old=StreamRows("SELECT name,category,quote FROM models",cancel).ToDictionary(r=>(string)r[0]!);
            var categories=Rows("SELECT name FROM categories").Select(r=>(string)r[0]!).ToHashSet();
            var changes=new List<PriceChange>();
            foreach(var model in catalog.Models)
            {
                cancel.ThrowIfCancellationRequested();
                var name=Name(model.Name);
                var row=old.GetValueOrDefault(name);
                string category=row?[1] as string ?? Group(name);
                if(!categories.Contains(category))category="待分组";
                var before=row?[2] is string data?Unpack<Quote>(data):null;
                if(model.Prices is not {Input:not null,Output:not null,Valid:true} prices)
                {
                    changes.Add(new(name,category,before,null,"跳过",model.Issue??"缺少有效报价"));
                    continue;
                }
                if(before is {Final:true} or {Currency:not "USD"} or {Unit:not 1000000})
                {
                    changes.Add(new(name,category,before,null,"跳过","保留本地最终价、币种或单位"));
                    continue;
                }
                // Missing remote fields must not erase a locally supplied cache price.
                var rates=prices with {Read=prices.Read??before?.Prices.Read,Write=prices.Write??before?.Prices.Write??0};
                var after=before==null ? new Quote("USD",1000000,rates) : before with {Prices=rates};
                bool missing=before==null || before is { Above:null,Peak:null,Prices:{Input:null,Output:null,Read:null,Write:null} };
                var status=row==null?"新增":missing?"补价":before!.Prices==rates?"相同":"更新";
                var notes=new List<string>();
                if(prices.Read==null)notes.Add(rates.Read==null?"命中价未知":"沿用命中价");
                if(prices.Write==null)notes.Add(before?.Prices.Write==null?"创建默认 0":"沿用创建价");
                if(before?.Peak!=null || before?.Above!=null)notes.Add("保留高级规则");
                changes.Add(new(name,category,before,after,status,string.Join(" · ",notes)));
            }
            var rows=changes.Select((c,i)=>c with {Company=catalog.Models[i].Company??Group(c.Name)})
                .GroupBy(c=>c.Company,StringComparer.OrdinalIgnoreCase)
                .SelectMany(group=>group.OrderBy(c=>c.Status=="跳过")).ToArray();
            return new(Id(),account.Provider,account.Id,rows,catalog.Invalid);
        }
    }
    public ImportResult ImportPrices(PricePreview preview,int[] selection,CancellationToken cancel=default)
    {
        var rows=preview.Rows;
        var chosen=selection;
        Require(chosen.Length>0 && chosen.Distinct().Count()==chosen.Length && chosen.All(i=>i>=0 && i<rows.Length && rows[i].Selectable),
            "请重新选择要导入的报价");
        int added=0,filled=0,updated=0;
        Write(()=>
        {
            Require(preview.Binding=="public" || LookupSite(preview.Provider).Id==preview.Binding,"远程账户已更换，请重新读取");
            foreach(var index in chosen)
            {
                cancel.ThrowIfCancellationRequested();
                var change=rows[index];
                var data=Rows("SELECT category,quote FROM models WHERE name=$0",change.Name).SingleOrDefault();
                Require((data==null)==(change.Status=="新增") && (data==null || data[0] as string==change.Category) &&
                    Pack(data?[1]==null?null:Unpack<Quote>(data[1]))==Pack(change.Before) &&
                    One("SELECT 1 FROM categories WHERE name=$0",change.Category)!=null,"模型池已变化，请重新读取原价");
                var quote=change.After!;
                quote.Validate();
                Require(!quote.Final && quote.Currency=="USD" && quote.Unit==1000000);
                Run("INSERT INTO models VALUES($0,$1,$2) ON CONFLICT(name) DO UPDATE SET quote=excluded.quote",
                    change.Name,change.Category,Pack(quote));
                if(change.Status=="新增")added++;
                else if(change.Status=="补价")filled++;
                else updated++;
            }
            cancel.ThrowIfCancellationRequested();
        });
        return new(added,filled,updated,rows.Length-chosen.Length+preview.Invalid);
    }
}
