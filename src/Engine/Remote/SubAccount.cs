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
    static Grant GrantFrom(JsonElement data,string site,long user)
    {
        var access=Text(data,"access_token");
        Require(!string.IsNullOrWhiteSpace(access) && access.Length<=16384 && !access.Any(char.IsWhiteSpace),"站点没有返回有效账户授权");
        var refresh=Text(data,"refresh_token");
        var until=GrantExpiry(data);
        Require(refresh==null || refresh.Length<=16384);
        return new(site,access!,refresh,until,user);
    }

    internal const string SubLoginRequired="sub2api 登录已失效，请重新登录";
    async Task<JsonElement> RefreshSub(string site,string refresh,CancellationToken cancel)
    {
        using var timeout=TimeoutFor(cancel);
        using var request=new HttpRequestMessage(HttpMethod.Post,site+"/api/v1/auth/refresh"){Content=JsonContent.Create(new {refresh_token=refresh})};
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        CheckVerification(response);
        Require(response.StatusCode is not (System.Net.HttpStatusCode.BadRequest or
            System.Net.HttpStatusCode.Unauthorized),SubLoginRequired);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(256*1024,timeout.Token);
        using var doc=JsonDocument.Parse(await response.Content.ReadAsStreamAsync(timeout.Token));
        Require(!ExpiredResponse(doc.RootElement),SubLoginRequired);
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
    async Task<JsonElement> VerifyOwner(Grant grant,CancellationToken cancel)
    {
        using var timeout=TimeoutFor(cancel);
        using var request=new HttpRequestMessage(HttpMethod.Get,grant.Origin+"/api/v1/auth/me");
        SetBearer(request,grant.Access);
        var result=await SendJson(request,timeout.Token,1024*1024);
        var profile=SubData(result);
        Require(profile.GetProperty("id").GetInt64()==grant.User,"登录与个人资料的账户身份不一致，未保存授权");
        if(Text(profile,"status") is string state)Require(state=="active","账户已停用");
        _=profile.GetProperty("balance").GetDecimal();
        return result;
    }

    static Grant DecodeSub(Binding account,string raw)
    {
        Require(account.Kind=="sub2api 账户" && raw.StartsWith(Envelope,StringComparison.Ordinal),SubLoginRequired);
        var grant=Ledger.Unpack<Grant>(raw[Envelope.Length..]);
        Require(account.Address==grant.Origin && Ledger.Site(account.Kind,account.Address)==grant.Origin,"账户授权与目标站点不一致");
        Require(account.Last?.AccountId==null || account.Last.AccountId==grant.User,"账户身份已改变，请重新绑定");
        return grant;
    }

    async Task<Renewal> RenewSub(Binding account,string raw,CancellationToken cancel)
    {
        var grant=DecodeSub(account,raw);
        Require(!string.IsNullOrEmpty(grant.Refresh),SubLoginRequired);
        var data=await RefreshSub(grant.Origin,grant.Refresh!,cancel);
        var updated=GrantFrom(data,grant.Origin,grant.User);
        // Some servers rotate only the access token. An explicit empty refresh
        // credential is not permission to reuse the previous one.
        if(!data.TryGetProperty("refresh_token",out _))updated=updated with {Refresh=grant.Refresh};
        Require(!string.IsNullOrWhiteSpace(updated.Refresh) && ValidExpiry(updated.Expires),RenewalUnavailable);
        return new(Envelope+Ledger.Pack(updated),await VerifyOwner(updated,cancel));
    }
}
