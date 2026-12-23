using static Deck.RemoteJson;
using System.Globalization;
using System.Text.Json;
using static Deck.Rules;

namespace Deck;

public record SiteModel(string Name, Rates? Prices, string? Issue=null,string? Company=null);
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
    public async Task<SiteCatalog> ModelPrices(Binding account,CancellationToken cancel)
    {
        Require(account.Kind is "New API" or "sub2api 账户" && account.Currency=="USD","此账户不支持读取模型原价");
        using var timeout=TimeoutFor(cancel);
        var ct=timeout.Token;
        const int limit=8*1024*1024;
        var parser=new SiteCatalogParser(ct);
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
        var channels=SubData(await Read(account,"/api/v1/channels/available",true,ct,limit));
        return parser.SubApi(channels);
    }
}
