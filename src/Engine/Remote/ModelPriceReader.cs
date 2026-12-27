using static Deck.RemoteJson;
using System.Globalization;
using System.Text.Json;
using static Deck.Rules;

namespace Deck;

public record SiteModel(string Name,Quote? Quote,string? Issue=null,string? Company=null,string? Channel=null,bool Review=false)
{
    public Rates? Prices=>Quote?.Prices;
}
public record SiteCatalog(SiteModel[] Models,int Invalid);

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
    public async Task<SiteCatalog> ModelPrices(Binding account,CancellationToken cancel,int offset=480)
    {
        Require(account.Kind is "New API" or "sub2api 账户" && account.Currency=="USD","此账户不支持读取模型原价");
        using var timeout=TimeoutFor(cancel);
        var ct=timeout.Token;
        const int limit=8*1024*1024;
        var parser=new SiteCatalogParser(ct,offset);
        if(account.Kind=="New API")
        {
            var anonymous=account.Id=="public";
            var status=Data(await Read(account,"api/status",false,ct));
            decimal scale=SiteCatalogParser.Number(status,"quota_per_unit")??0;
            Require(scale>0,"无法确定站点额度单位，未导入价格");
            var response=await Read(account,"api/pricing",!anonymous,ct,limit);
            if(anonymous && response.TryGetProperty("success",out var ok) && ok.ValueKind==JsonValueKind.False)
                throw new InvalidDataException("站点未开放公开报价。若需要登录，请绑定账户并清空网址后重试");
            return parser.NewApi(response,scale);
        }
        const string path="/api/v1/channels/available";
        int count=0,size=0;
        int? expected=null;
        for(var page=1;page<=20;page++)
        {
            var data=SubData(await Read(account,page==1?path:$"{path}?page={page}&page_size={size}",true,ct,limit));
            var paged=data.ValueKind==JsonValueKind.Object;
            var channels=paged && data.TryGetProperty("items",out var items)?items:
                paged && data.TryGetProperty("channels",out var rows)?rows:data;
            parser.SubPage(channels);
            count+=channels.GetArrayLength();
            if(!paged || !data.TryGetProperty("total",out var total))
            {
                Require(page==1,"渠道分页信息不完整，请重新读取");
                return parser.Finish();
            }
            expected??=total.GetInt32();
            if(page==1)size=data.TryGetProperty("page_size",out var n)?n.GetInt32():channels.GetArrayLength();
            Require(total.GetInt32()==expected && count<=expected && size>0 && channels.GetArrayLength()>0 &&
                (!data.TryGetProperty("page",out var current) || current.GetInt32()==page),
                "站点返回的渠道列表不完整，请重新读取");
            if(count==expected)return parser.Finish();
        }
        throw new InvalidDataException("渠道列表超出可读取范围");
    }
}
