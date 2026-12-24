using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using static Deck.RemoteJson;
using static Deck.Rules;

namespace Deck;

public sealed partial class RemoteClient
{
    const string NewEnvelope = "Deck.NewAccount.1\n";
    const string RefreshPath = "/api/user/auth/refresh";
    internal const string NewLoginRequired = "New API 登录已失效，请重新登录";
    sealed record NewGrant(string Origin,string User,string? Access,string? Session,
        string? Refresh,long Expires,string? Username,string? Password,string? SessionId=null);
    public sealed class NewApiWebLoginRequired : Exception
    {
        public NewApiWebLoginRequired() : base("请在站点网页完成登录和验证") { }
    }

    public static bool ValidUsername(string name) => name.Length is >0 and <=320
        && !name.Any(char.IsControl) && !string.IsNullOrWhiteSpace(name);

    // Only the native prompt can request saved input, and only for this exact binding and origin.
    public (string Username,string Password)? RememberedLogin(Binding account,string site)
    {
        if(account.Kind!="New API" || account.Address!=site)return null;
        var raw=credential(resolveFile?.Invoke(account)??account.Id);
        if(!raw.StartsWith(NewEnvelope,StringComparison.Ordinal))return null;
        var grant=Decode(account,raw);
        return grant is {Username:{} name,Password:{} password} ? (name,password) : null;
    }

    static NewGrant Decode(Binding account,string raw)
    {
        Require(account.Kind=="New API" && raw.StartsWith(NewEnvelope,StringComparison.Ordinal),NewLoginRequired);
        var grant=Ledger.Unpack<NewGrant>(raw[NewEnvelope.Length..]);
        Require(grant.Origin==account.Address && Ledger.Site(account.Kind,account.Address)==grant.Origin
            && grant.User==account.User,"账户授权与站点或用户不一致");
        return grant;
    }

    // Each login uses an isolated cookie jar. Never put credentials on HttpClient.DefaultRequestHeaders.
    async Task<JsonElement> NewPost(string origin,string path,object body,CookieContainer jar,CancellationToken cancel,
        string? sessionId=null)
    {
        using var timeout=TimeoutFor(cancel);
        var target=new Uri(origin+path);
        using var request=new HttpRequestMessage(HttpMethod.Post,target){Content=JsonContent.Create(body)};
        request.Headers.Add("Origin",origin);
        if(sessionId!=null)request.Headers.Add("X-Auth-Session",sessionId);
        var cookies=jar.GetCookieHeader(target);
        if(cookies.Length>0)request.Headers.Add("Cookie",cookies);
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(256*1024,timeout.Token);
        using var doc=JsonDocument.Parse(await response.Content.ReadAsStreamAsync(timeout.Token));
        var result=doc.RootElement;
        Require(result.TryGetProperty("success",out var success) && success.ValueKind==JsonValueKind.True,
            "登录验证未通过，请核对账户或使用访问令牌");
        if(response.Headers.TryGetValues("Set-Cookie",out var headers))
            foreach(var header in headers)jar.SetCookies(target,header);
        return result.GetProperty("data").Clone();
    }

    static NewGrant GrantFor(string site,JsonElement data,CookieContainer jar)=>GrantFor(site,data,
        jar.GetCookies(new Uri(site+"/api/user/self"))["session"]?.Value,
        jar.GetCookies(new Uri(site+RefreshPath))["new_api_refresh"]?.Value);

    static NewGrant GrantFor(string site,JsonElement data,string? session,string? refresh)
    {
        var user=data.TryGetProperty("user",out var nested)?nested:data;
        var id=user.GetProperty("id").GetInt64();
        Require(id>0,"站点没有返回用户 ID");
        var access=Text(data,"access_token");
        var sid=data.TryGetProperty("session",out var current) && current.ValueKind==JsonValueKind.Object?Text(current,"sid"):null;
        long expires=data.TryGetProperty("access_expires_at",out var at)?at.GetInt64():0;
        Require(access is {Length:>0 and <=16384} && !access.Any(char.IsWhiteSpace)
            || access==null && CookieValue(session),"未取得有效登录授权，请使用访问令牌");
        Require(refresh==null || CookieValue(refresh),"站点返回的续期授权无效");
        Require(sid==null || sid is {Length:>0 and <=256} && sid.All(c=>c is >= '!' and <= '~'),
            "站点返回的会话标识无效");
        return new(site,id.ToString(CultureInfo.InvariantCulture),access,access==null?session:null,
            access==null?null:refresh,expires,null,null,sid);
    }

    static bool CookieValue(string? value)=>value is {Length:>0 and <=4096} &&
        value.All(c=>c is >= '!' and <= '~' && c is not ('"' or ',' or ';' or '\\'));

    static void AuthorizeNew(HttpRequestMessage request,NewGrant grant)
    {
        if(grant.Access!=null)request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",grant.Access);
        else request.Headers.Add("Cookie","session="+grant.Session);
        request.Headers.Add("New-Api-User",grant.User);
    }

    async Task VerifyNewOwner(NewGrant grant,CancellationToken cancel)
    {
        using var timeout=TimeoutFor(cancel);
        using var request=new HttpRequestMessage(HttpMethod.Get,grant.Origin+"/api/user/self");
        AuthorizeNew(request,grant);
        var profile=Data(await SendJson(request,timeout.Token,1024*1024));
        Require(profile.GetProperty("id").GetRawText()==grant.User,"登录与个人资料的账户身份不一致，未保存授权");
        Require(!profile.TryGetProperty("status",out var status) || status.GetInt32()==1,"账户已停用");
        cancel.ThrowIfCancellationRequested();
    }

    public async Task CheckNewApiPasswordLogin(string address,CancellationToken cancel)
    {
        var site=Ledger.Site("New API",address);
        JsonElement settings;
        using var timeout=TimeoutFor(cancel);
        try
        {
            settings=Data(await Read(new("","","New API",site,null,"USD"),"/api/status",false,timeout.Token));
        }
        catch(Exception ex) when(ex is JsonException ||
            ex is HttpRequestException {StatusCode:HttpStatusCode.Forbidden or HttpStatusCode.ServiceUnavailable})
        {throw new NewApiWebLoginRequired();}
        bool Enabled(string key)=>settings.TryGetProperty(key,out var flag) && flag.ValueKind==JsonValueKind.True;
        if(Enabled("turnstile_check") || Enabled("turnstile_enabled") || Enabled("password_login_encryption_enabled") ||
            settings.TryGetProperty("password_login_enabled",out _) && !Enabled("password_login_enabled"))
            throw new NewApiWebLoginRequired();
    }

    public async Task<(string User,string Grant)> CompleteNewApiWebLogin(string address,JsonElement data,string? session,
        string? refresh,CancellationToken cancel)
    {
        var grant=GrantFor(Ledger.Site("New API",address),data,session,refresh);
        await VerifyNewOwner(grant,cancel);
        return (grant.User,NewEnvelope+Ledger.Pack(grant));
    }

    public async Task<(string User,string Grant)> SignInNewApi(string address,string username,string password,
        bool remember,Func<string?> secondFactor,CancellationToken cancel,Action<string>? progress=null)
    {
        var site=Ledger.Site("New API",address);
        Require(ValidUsername(username) && password.Length is >0 and <=8192,"请填写用户名或邮箱和密码");
        progress?.Invoke("正在读取站点设置…");
        await CheckNewApiPasswordLogin(site,cancel);
        cancel.ThrowIfCancellationRequested();
        var jar=new CookieContainer();
        progress?.Invoke("正在登录账户…");
        var data=await NewPost(site,"/api/user/login",new{username,password},jar,cancel);
        if(data.TryGetProperty("require_2fa",out var otp) && otp.ValueKind==JsonValueKind.True ||
            data.TryGetProperty("require_verification",out var challenge) && challenge.ValueKind==JsonValueKind.True)
        {
            var flow=Text(data,"flow_token");
            if(data.TryGetProperty("methods",out var methods) && methods.ValueKind==JsonValueKind.Array &&
                !methods.EnumerateArray().Any(x=>x.ValueKind==JsonValueKind.Object &&
                    (!x.TryGetProperty("available",out var allowed) || allowed.ValueKind==JsonValueKind.True) &&
                    (Text(x,"method")??Text(x,"type")) is "2fa" or "totp" or "two_factor"))
                throw new NewApiWebLoginRequired();
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke("正在等待动态码…");
            var code=secondFactor()??throw new LoginCancelled();
            Require(code.Length==6 && code.All(char.IsAsciiDigit),"请输入六位动态验证码");
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke("正在核对动态码…");
            data=flow==null ? await NewPost(site,"/api/user/login/2fa",new{code},jar,cancel)
                : await NewPost(site,"/api/user/login/verify",new{flow_token=flow,code},jar,cancel);
        }
        var grant=GrantFor(site,data,jar);
        progress?.Invoke("正在核对账户…");
        await VerifyNewOwner(grant,cancel);
        if(remember)grant=grant with {Username=username,Password=password};
        return (grant.User,NewEnvelope+Ledger.Pack(grant));
    }

    async Task<NewGrant> CurrentNewGrant(Binding account,string file,string raw,CancellationToken cancel)
    {
        static bool Due(NewGrant g)=>g.Expires>0 && g.Expires<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30;
        var grant=Decode(account,raw);
        if(!Due(grant))return grant;
        await renewal.WaitAsync(cancel);
        try
        {
            // A concurrent balance or factor request may already have rotated this grant.
            grant=Decode(account,credential(file));
            if(!Due(grant))return grant;
            Require(saveGrant!=null && !string.IsNullOrEmpty(grant.Refresh),NewLoginRequired);
            var jar=new CookieContainer();
            jar.Add(new Uri(grant.Origin),new Cookie("new_api_refresh",grant.Refresh,"/api/user/auth"));
            var data=await NewPost(grant.Origin,RefreshPath,new{},jar,cancel,grant.SessionId);
            var updated=GrantFor(grant.Origin,data,jar);
            Require(updated.User==grant.User && updated.Access!=null && updated.Refresh!=null &&
                (grant.SessionId==null || updated.SessionId==grant.SessionId) && updated.Expires>0 && !Due(updated),NewLoginRequired);
            await VerifyNewOwner(updated,cancel);
            updated=updated with {Username=grant.Username,Password=grant.Password};
            saveGrant!(account,NewEnvelope+Ledger.Pack(updated));
            return updated;
        }
        finally{renewal.Release();}
    }
}
