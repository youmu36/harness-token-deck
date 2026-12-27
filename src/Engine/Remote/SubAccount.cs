using static Deck.RemoteJson;
using System.Net.Http.Json;
using System.Text.Json;
using static Deck.Rules;
namespace Deck;

public sealed partial class RemoteClient
{
    // The envelope belongs to one HTTPS origin and is written only through the protected desktop store.
    sealed record Grant(string Origin,string Access,string? Refresh,long Expires,long User);
    const string Envelope="Deck.SubAccount.1\n";
    readonly SemaphoreSlim renewal=new(1,1);
    static Grant GrantFrom(JsonElement data,string site,long user)
    {
        var access=Text(data,"access_token");
        Require(!string.IsNullOrWhiteSpace(access) && access.Length<=16384 && !access.Any(char.IsWhiteSpace),"站点没有返回有效账户授权");
        var refresh=Text(data,"refresh_token");
        var lifetime=Money(data,"expires_in");
        long until=lifetime is >0 and <=31536000?DateTimeOffset.UtcNow.ToUnixTimeSeconds()+(long)lifetime:0;
        Require(refresh==null || refresh.Length<=16384);
        return new(site,access!,refresh,until,user);
    }

    internal const string SubLoginRequired="sub2api 登录已失效，请重新登录";
    async Task<JsonElement> RefreshSub(string site,string refresh,CancellationToken cancel)
    {
        using var timeout=TimeoutFor(cancel);
        using var request=new HttpRequestMessage(HttpMethod.Post,site+"/api/v1/auth/refresh"){Content=JsonContent.Create(new {refresh_token=refresh})};
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        Require(response.StatusCode is not (System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Forbidden or
            System.Net.HttpStatusCode.Unauthorized),SubLoginRequired);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(256*1024,timeout.Token);
        using var doc=JsonDocument.Parse(await response.Content.ReadAsStreamAsync(timeout.Token));
        return SubData(doc.RootElement).Clone();
    }

    public async Task<string> CompleteSubWebLogin(string address,JsonElement data,CancellationToken cancel)
    {
        var site=Ledger.Site("sub2api 账户",address);
        Require(!data.TryGetProperty("requires_2fa",out var pending) || pending.ValueKind!=JsonValueKind.True,"请完成双重验证");
        var user=data.GetProperty("user").GetProperty("id").GetInt64();
        Require(user>0);
        var grant=GrantFrom(data,site,user);
        await VerifyOwner(grant,cancel);
        cancel.ThrowIfCancellationRequested();
        return Envelope+Ledger.Pack(grant);
    }

    // Verify a new grant before it replaces a working binding or can be used for prices or orders.
    async Task VerifyOwner(Grant grant,CancellationToken cancel)
    {
        var check=new RemoteClient(http,_=>grant.Access);
        var profile=await check.Query(new("","","sub2api 账户",grant.Origin,null,"USD"),cancel);
        Require(profile.AccountId==grant.User,"登录与个人资料的账户身份不一致，未保存授权");
    }

    async Task<string> Access(Binding account,string file,string raw,CancellationToken cancel)
    {
        if(account.Kind!="sub2api 账户" || !raw.StartsWith(Envelope,StringComparison.Ordinal))return raw.Trim();
        await renewal.WaitAsync(cancel);
        try
        {
            var grant=Ledger.Unpack<Grant>(credential(file)[Envelope.Length..]);
            Require(account.Address==grant.Origin && Ledger.Site(account.Kind,account.Address)==grant.Origin,"账户授权与目标站点不一致");
            Require(account.Last?.AccountId==null || account.Last.AccountId==grant.User,"账户身份已改变，请重新绑定");
            if(grant.Expires>0 && DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30>=grant.Expires)
            {
                Require(!string.IsNullOrEmpty(grant.Refresh) && saveGrant!=null,SubLoginRequired);
                var data=await RefreshSub(grant.Origin,grant.Refresh!,cancel);
                var updated=GrantFrom(data,grant.Origin,grant.User);
                Require(!string.IsNullOrWhiteSpace(updated.Refresh) && updated.Expires>0,"站点未返回完整续期信息");
                await VerifyOwner(updated,cancel);
                cancel.ThrowIfCancellationRequested();
                saveGrant!(account,Envelope+Ledger.Pack(updated));
                grant=updated;
            }
            return grant.Access;
        }
        finally{renewal.Release();}
    }
}
