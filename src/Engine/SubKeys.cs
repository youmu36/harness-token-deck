using System.Globalization;
using System.Text.Json;
using static Deck.Rules;
namespace Deck;

// Only masked rows survive a read. Detail reads never need the account's key list.
public sealed record WebPrices(string Owner,SiteRatio[] Groups,SiteToken[] Tokens)
{
    public SiteRatio Ratio(Binding site,FactorLink link)
    {
        Require(site.Kind==Ledger.WebKind && site.Provider==link.Provider && site.Id==link.Binding && Owner==site.User,
            "网页账户已变化，请重新登录");
        return RemoteClient.VerifyRatio(link,Tokens.SingleOrDefault(t=>t.Id==link.TokenId),Groups);
    }
}

public sealed class SubKeys(string site,string? expectedOwner,long? selected=null)
{
    readonly HashSet<long> ids=[];
    readonly List<(SiteToken Token,long Group)> tokens=[];
    JsonElement groups,rates;
    string? owner;
    int? total;
    int pages;
    public int NextPage=>ids.Count<total?pages+1:0;
    public static SiteRatio[] ReadGroups(JsonElement available,JsonElement rates)=>
        RemoteClient.ParseSubGroups(available.GetProperty("data"),rates.GetProperty("data"));
    public static bool SameOrigin(string site,string url)=>Uri.TryCreate(url,UriKind.Absolute,out var uri) &&
        uri.Scheme=="https" && uri.UserInfo=="" && uri.GetLeftPart(UriPartial.Authority)==site;
    public bool Accepts(string url)
    {
        if(!SameOrigin(site,url))return false;
        var uri=new Uri(url);
        if(uri.AbsolutePath is "/api/v1/groups/available" or "/api/v1/groups/rates")return true;
        if(selected!=null)return selected>0 && uri.AbsolutePath==$"/api/v1/keys/{selected}";
        if(uri.AbsolutePath!="/api/v1/keys")return false;
        // The site's sidebar also asks for page 1, filtered by status=active.
        var query=System.Web.HttpUtility.ParseQueryString(uri.Query);
        return query["status"]==null && query["search"]==null && query["group_id"]==null;
    }

    void AddRow(JsonElement row)
    {
        var user=row.GetProperty("user_id").GetInt64();
        owner??=user.ToString(CultureInfo.InvariantCulture);
        Require(user>0 && owner==user.ToString(CultureInfo.InvariantCulture) && (expectedOwner==null || owner==expectedOwner),
            "网页账户已变化，请重新登录");
        var number=row.GetProperty("id").GetInt64();
        Require(number>0 && (selected==null || number==selected),"密钥编号不符，请重新关联");
        Require(ids.Add(number),"密钥列表发生变化，请重新读取");
        if(RemoteClient.SubGroupId(row) is long gid)tokens.Add((RemoteClient.MaskedToken(row,""),gid));
    }

    public WebPrices? Add(string url,JsonElement response)
    {
        Require(Accepts(url) && response.GetProperty("code").GetInt32()==0,"请在远程账户中重新登录 sub2api 网页");
        var data=response.GetProperty("data");
        switch(new Uri(url).AbsolutePath)
        {
            case "/api/v1/groups/available":groups=data.Clone();break;
            case "/api/v1/groups/rates":rates=data.Clone();break;
            case "/api/v1/keys":
                var count=data.GetProperty("total").GetInt32();
                Require(count>0,"当前账户没有密钥，请先在站点创建并分组");
                Require(count<=2000 && pages<200,"密钥列表超过 2,000 条或 200 页");
                Require(total==null || total==count,"密钥总数已变化，请重新加载别名");
                var page=data.GetProperty("page").GetInt32();
                var requested=System.Web.HttpUtility.ParseQueryString(new Uri(url).Query)["page"];
                Require(page==pages+1 && (requested==null || requested==page.ToString(CultureInfo.InvariantCulture)),
                    "站点返回的密钥页码不符，请重新加载别名");
                total=count;
                pages++;
                var items=data.GetProperty("items");
                Require(items.GetArrayLength()>0 && ids.Count+items.GetArrayLength()<=count,"密钥分页不完整");
                foreach(var row in items.EnumerateArray())AddRow(row);
                break;
            default:
                total=1;
                AddRow(data);
                break;
        }
        if(owner==null || ids.Count!=total || groups.ValueKind==JsonValueKind.Undefined || rates.ValueKind==JsonValueKind.Undefined)return null;
        var prices=RemoteClient.ParseSubGroups(groups,rates);
        var lookup=prices.ToDictionary(g=>g.Id!.Value);
        return new(owner,prices,tokens.Where(t=>lookup.ContainsKey(t.Group))
            .Select(t=>t.Token with {Group=lookup[t.Group].Group}).ToArray());
    }
}
