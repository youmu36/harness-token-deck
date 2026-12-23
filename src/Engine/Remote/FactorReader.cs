using static Deck.FactorRules;
using static Deck.RemoteJson;
using System.Text.Json;
using System.Net.Http.Headers;
using System.Globalization;
using static Deck.Rules;

namespace Deck;

public sealed partial class RemoteClient
{
    async Task<SiteRatio[]> SubGroups(Binding account,CancellationToken ct)
    {
        var rows=SubData(await Read(account,"/api/v1/groups/available",true,ct));
        var rates=SubData(await Read(account,"/api/v1/groups/rates",true,ct));
        return ParseSubGroups(rows,rates);
    }
    public async Task<SiteRatio[]> Groups(Binding account,CancellationToken cancel)
    {
        using var timeout=TimeoutFor(cancel);
        if(account.Kind=="sub2api 账户")return await SubGroups(account,timeout.Token);
        Require(account.Kind=="New API");
        var data=Data(await Read(account,"/api/user/self/groups",true,timeout.Token));
        var groups=new List<SiteRatio>();
        var seen=new HashSet<string>();
        foreach(var entry in data.EnumerateObject())
        {
            Require(seen.Add(entry.Name),"站点返回重复分组");
            if(entry.Name=="auto" || entry.Value.ValueKind!=JsonValueKind.Object || !entry.Value.TryGetProperty("ratio",out var field)) continue;
            if(FixedRate(field,out var ratio))groups.Add(new(entry.Name,ratio));
        }
        Require(groups.Count>0,"没有可用的固定倍率");
        return groups.ToArray();
    }
    static SiteToken? Token(JsonElement item,SiteRatio[]? sub)
    {
        string? group;
        if(sub!=null)
        {
            if(SubGroupId(item) is not long gid)return null;
            group=sub.SingleOrDefault(g=>g.Id==gid)?.Group;
        }
        else
        {
            if(item.TryGetProperty("status",out var status) && status.GetInt32()!=1)return null;
            group=item.GetProperty("group").GetString();
        }
        if(string.IsNullOrWhiteSpace(group) || group=="auto")return null;
        return MaskedToken(item,group);
    }
    public async Task<SiteToken[]> Tokens(Binding account,SiteRatio[] groups,CancellationToken cancel)
    {
        bool sub=account.Kind=="sub2api 账户";
        Require((sub || account.Kind=="New API"),"请先绑定远程账户");
        using var timeout=TimeoutFor(cancel);
        var tokens=new List<SiteToken>();
        var count=0;
        for(int page=1;page<=20;page++)
        {
            var data=sub ? SubData(await Read(account,$"/api/v1/keys?page={page}&page_size=100",true,timeout.Token)):
                Data(await Read(account,$"/api/token/?p={page}&page_size=100",true,timeout.Token));
            var items=data.ValueKind==JsonValueKind.Array?data:data.GetProperty("items");
            foreach(var item in items.EnumerateArray())
                if(Token(item,sub?groups:null) is { } token)tokens.Add(token);
            count+=items.GetArrayLength();
            if(data.ValueKind==JsonValueKind.Array || !data.TryGetProperty("total",out var total) || count>=total.GetInt32())break;
            Require(items.GetArrayLength()>0 && page<20,"密钥列表不完整，请缩小范围后重试");
        }
        Require(tokens.DistinctBy(t=>t.Id).Count()==tokens.Count,"密钥列表发生变化，请重新读取");
        return tokens.ToArray();
    }
    public async Task<SiteRatio> Ratio(Binding account,FactorLink link,CancellationToken cancel)
    {
        using var timeout=TimeoutFor(cancel);
        var id=link.TokenId??throw new InvalidDataException("请重新关联远程密钥");
        Require(id>0 && link.Binding==account.Id && link.Provider==account.Provider && account.Kind is "New API" or "sub2api 账户");
        bool sub=account.Kind=="sub2api 账户";
        var raw=sub?SubData(await Read(account,$"/api/v1/keys/{id}",true,timeout.Token)):
            Data(await Read(account,$"/api/token/{id}",true,timeout.Token));
        var groups=await Groups(account,timeout.Token);
        var token=Token(raw,sub?groups:null);
        return VerifyRatio(link,token,groups);
    }
}
