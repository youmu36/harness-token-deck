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

    async Task<JsonElement> Authenticate(string site,string endpoint,object body,CancellationToken cancel)
    {
        using var timeout=TimeoutFor(cancel);
        using var request=new HttpRequestMessage(HttpMethod.Post,site+"/api/v1/auth/"+endpoint){Content=JsonContent.Create(body)};
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        if(endpoint!="refresh" && response.StatusCode!=System.Net.HttpStatusCode.BadRequest)
            response.EnsureSuccessStatusCode();
        Require(response.IsSuccessStatusCode,endpoint=="refresh"?"账户授权无法续期，请重新登录":"登录未通过，请核对账户信息或站点验证要求");
        await response.Content.LoadIntoBufferAsync(256*1024,timeout.Token);
        using var doc=JsonDocument.Parse(await response.Content.ReadAsStreamAsync(timeout.Token));
        return SubData(doc.RootElement).Clone();
    }

    public sealed class LoginCancelled : OperationCanceledException;
    public static bool ValidEmail(string value)=>value.Length is >0 and <=320 &&
        System.Net.Mail.MailAddress.TryCreate(value,out var address) && address.Address==value && !value.Any(char.IsWhiteSpace);

    public async Task<string> SignIn(string address,string email,string password,Func<string?> secondFactor,
        CancellationToken cancel,Action<string>? progress=null)
    {
        var stage="读取站点设置";
        void Begin(string name){stage=name;progress?.Invoke("正在"+name+"…");}
        try
        {
            var site=Ledger.Site("sub2api 账户",address);
            Require(ValidEmail(email) && password.Length is >0 and <=8192,"请填写有效的登录邮箱和密码");
            Begin(stage);
            JsonElement settings;
            using(var timeout=TimeoutFor(cancel))
                settings=SubData(await Read(new("","","sub2api 账户",site,null,"USD"),"/api/v1/settings/public",false,timeout.Token));
            foreach(var key in new[]{"turnstile_enabled","tencent_captcha_enabled","aliyun_captcha_enabled"})
                Require(!settings.TryGetProperty(key,out var enabled) || enabled.ValueKind!=JsonValueKind.True,
                    "站点要求网页人机验证，未提交密码。请选「网页登录同步倍率」，余额可另用 API Key 查询。");
            Begin("登录账户");
            var data=await Authenticate(site,"login",new{email,password},cancel);
            password="";
            if(data.TryGetProperty("requires_2fa",out var otp) && otp.ValueKind==JsonValueKind.True)
            {
                var token=Text(data,"temp_token");
                cancel.ThrowIfCancellationRequested();
                Begin("等待动态码");
                var code=secondFactor()??throw new LoginCancelled();
                cancel.ThrowIfCancellationRequested();
                Require(token is {Length:>0} && code.Length==6 && code.All(char.IsAsciiDigit),"请输入六位动态验证码");
                Begin("核对动态码");
                data=await Authenticate(site,"login/2fa",new{temp_token=token,totp_code=code},cancel);
            }
            var user=data.GetProperty("user").GetProperty("id").GetInt64();
            Require(user>0);
            var grant=GrantFrom(data,site,user);
            Begin("核对账户");
            await VerifyOwner(grant,cancel);
            return Envelope+Ledger.Pack(grant);
        }
        catch(OperationCanceledException ex) when(ex is not LoginCancelled && !cancel.IsCancellationRequested)
        {throw new InvalidDataException(stage+"超时，请检查网络后重试");}
    }

    // Verify a new grant before it replaces a working binding or can be used for prices or orders.
    async Task VerifyOwner(Grant grant,CancellationToken cancel)
    {
        var check=new RemoteClient(http,_=>grant.Access);
        var profile=await check.Query(new("","","sub2api 账户",grant.Origin,null,"USD"),cancel);
        Require(profile.AccountId==grant.User,"登录与个人资料的账户身份不一致，未保存授权");
    }

    async Task<string> Access(Binding account,string file,CancellationToken cancel)
    {
        var raw=credential(file);
        if(account.Kind!="sub2api 账户" || !raw.StartsWith(Envelope,StringComparison.Ordinal))return raw.Trim();
        await renewal.WaitAsync(cancel);
        try
        {
            var grant=Ledger.Unpack<Grant>(credential(file)[Envelope.Length..]);
            Require(account.Address==grant.Origin && Ledger.Site(account.Kind,account.Address)==grant.Origin,"账户授权与目标站点不一致");
            Require(account.Last?.AccountId==null || account.Last.AccountId==grant.User,"账户身份已改变，请重新登录");
            if(grant.Expires>0 && DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30>=grant.Expires)
            {
                Require(!string.IsNullOrEmpty(grant.Refresh) && saveGrant!=null,"访问令牌已过期，请重新登录");
                var data=await Authenticate(grant.Origin,"refresh",new{refresh_token=grant.Refresh},cancel);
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
