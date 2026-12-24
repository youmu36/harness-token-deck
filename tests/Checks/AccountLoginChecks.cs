using Deck;
using System.Net;
using System.Text.Json;

static class AccountLoginChecks
{
    const string Site="https://new.invalid";
    const string Login="fixture-account";
    const string Password="fixture-password";

    public static async Task Run(Action<bool,string> check)
    {
        await SubAccountTimeouts(check);
        var server=new SiteHandler();
        using var http=new HttpClient(server);
        string saved="";
        int saves=0;
        var client=new RemoteClient(http,_=>saved,saveGrant:(_,grant)=>{saved=grant;saves++;});
        var account=new Binding("fixture","p","New API",Site,"17","USD");
        Task<(string User,string Grant)> SignIn(bool remember=true)=>client.SignInNewApi(
            Site,Login,Password,remember,()=>"123456",default);
        async Task Reject(Func<Task> action,string reason)
        {
            try {await action();throw new Exception("Not rejected: "+reason);}
            catch(Exception ex) when(ex is InvalidDataException or OperationCanceledException or RemoteClient.NewApiWebLoginRequired)
            {check(!ex.Message.Contains(Password),reason);}
        }

        server.Captcha=true;
        await Reject(()=>SignIn(),"New API refuses automated challenge");
        check(server.Logins==0,"no password submitted when verification is required");
        server.Captcha=false;
        saved=(await SignIn(false)).Grant;
        check((await client.Query(account,default)).Balance==3 && client.RememberedLogin(account,Site)==null,
            "password-only login works without saving the password");
        server.TwoFactor=true;
        await Reject(()=>client.SignInNewApi(Site,Login,Password,true,()=>null,default),"cancel New API OTP");
        var initial=await SignIn(false);
        saved=initial.Grant;
        check(initial.User=="17" && !saved.Contains(Password) && !saved.Contains(Login) && !saved.Contains("123456"),
            "legacy login returns user ID without remembering input by default");
        check((await client.Query(account,default)).Balance==3 && (await client.Groups(account,default)).Single().Factor==2,
            "cookie login supports balance and groups");
        check((await client.Tokens(account,[],default)).Single().Id==42 &&
            (await client.ModelPrices(account,default)).Models.Length==1,"authenticated alias and price reads");
        await client.ModelPrices(RemoteClient.PublicPrices(Site),default);
        check(server.Anonymous==1,"same-origin public pricing stays anonymous");
        saved=(await SignIn()).Grant;
        check(client.RememberedLogin(account,Site)==(Login,Password) &&
            client.RememberedLogin(account,"https://other.invalid")==null,"saved login restricted to bound site");
        await Reject(()=>client.Groups(account with {Address="https://other.invalid"},default),"reject grant reuse on another site");
        await Reject(()=>client.Groups(account with {User="7"},default),"reject grant reuse for another owner");
        server.WrongOwner=true;
        await Reject(()=>SignIn(),"reject login when profile ID does not match");
        server.WrongOwner=false;
        server.Modern=true;
        saved=(await SignIn()).Grant;
        var reads=await Task.WhenAll(Enumerable.Range(0,3).Select(_=>client.Query(account,default)));
        check(reads.All(r=>r.Balance==3) && server.Refreshes==1 && saves==1 &&
            client.RememberedLogin(account,Site)==(Login,Password),"modern access refresh rotates once, preserves opt-in");
        server.Deny=true;
        await Reject(()=>client.Query(account,default),"expired interactive session asks for explicit re-login");
        check(server.Logins==6 && saves==1,"background reads never replay password");
        server.Deny=false;
        server.RequireSessionId=true;
        using var web=JsonDocument.Parse("""
            {"user":{"id":17},"access_token":"temporary","access_expires_at":1,"session":{"sid":"browser-session"}}
            """);
        saved=(await client.CompleteNewApiWebLogin(Site,web.RootElement,null,"initial",default)).Grant;
        var restarted=new RemoteClient(http,_=>saved,saveGrant:(_,grant)=>{saved=grant;saves++;});
        var balances=await Task.WhenAll(Enumerable.Range(0,3).Select(_=>restarted.Query(account,default)));
        check(balances.All(r=>r.Balance==3) && server.Refreshes==2 && saves==2 &&
            restarted.RememberedLogin(account,Site)==null && server.Logins==6,
            "browser session reloads and rotates once after restart without saving password");
    }

    sealed class SiteHandler : HttpMessageHandler
    {
        public bool Captcha, TwoFactor, Modern, WrongOwner, Deny, RequireSessionId;
        public int Logins, Refreshes, Anonymous;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken token)
        {
            if(r.RequestUri!.GetLeftPart(UriPartial.Authority)!=Site)throw new Exception("wrong origin");
            var path=r.RequestUri.AbsolutePath;
            var cookie=r.Headers.TryGetValues("Cookie",out var cookies)?cookies.Single():null;
            var bearer=r.Headers.Authorization?.Parameter;
            var owner=r.Headers.TryGetValues("New-Api-User",out var users)?users.Single():null;
            HttpResponseMessage Reply(object data,string? set=null)
            {
                var response=new HttpResponseMessage {Content=new StringContent(JsonSerializer.Serialize(new {success=true,data}))};
                if(set!=null)response.Headers.Add("Set-Cookie",set+"; HttpOnly; Secure");
                return response;
            }
            HttpResponseMessage Bundle(bool fresh)
            {
                var expiry=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+(fresh?3600:2);
                var access=fresh?"renewed":"temporary";
                object data=RequireSessionId?new{user=new{id=17},access_token=access,access_expires_at=expiry,
                    session=new{sid="browser-session"}}:new{user=new{id=17},access_token=access,access_expires_at=expiry};
                return Reply(data,"new_api_refresh="+(fresh?"next":"initial")+"; Path=/api/user/auth");
            }
            if(path=="/api/status" && bearer==null && owner==null && cookie==null)
                return Reply(new{quota_per_unit=100,turnstile_check=Captcha});
            if(r.Method==HttpMethod.Post && bearer==null && owner==null)
            {
                using var doc=JsonDocument.Parse(await r.Content!.ReadAsStringAsync(token));
                var body=doc.RootElement;
                if(path=="/api/user/login" && cookie==null && body.GetProperty("username").GetString()==Login &&
                    body.GetProperty("password").GetString()==Password)
                {
                    Logins++;
                    if(Modern)return Reply(new{require_verification=true,flow_token="challenge",methods=new[]{new{method="2fa",available=true}}});
                    return TwoFactor ? Reply(new{require_2fa=true},"session=pending; Path=/")
                        : Reply(new{id=17},"session=verified; Path=/");
                }
                if(path=="/api/user/auth/refresh" && cookie=="new_api_refresh=initial")
                {
                    if(RequireSessionId && (!r.Headers.TryGetValues("X-Auth-Session",out var session) ||
                        session.Single()!="browser-session"))throw new Exception("refresh session ID missing");
                    Refreshes++;
                    await Task.Delay(25,token);
                    return Bundle(true);
                }
                if(path=="/api/user/login/verify" && body.GetProperty("flow_token").GetString()=="challenge"
                    && body.GetProperty("code").GetString()=="123456")return Bundle(false);
                if(path=="/api/user/login/2fa" && cookie=="session=pending" && body.GetProperty("code").GetString()=="123456")
                    return Reply(new{id=17},"session=verified; Path=/");
            }
            if(path=="/api/pricing" && bearer==null && owner==null && cookie==null)Anonymous++;
            else if(owner!="17" || !(cookie=="session=verified" && bearer==null ||
                cookie==null && bearer is "temporary" or "renewed"))throw new Exception("unexpected authorization "+path);
            if(Deny)return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            return path switch
            {
                "/api/user/self"=>Reply(new{id=WrongOwner?99:17,quota=300,status=1}),
                "/api/user/self/groups"=>Reply(new{normal=new{ratio=2}}),
                "/api/token/"=>Reply(new[]{new{id=42,name="demo",group="normal"}}),
                "/api/pricing"=>Reply(new[]{new{model_name="gpt-test",quota_type=0,model_ratio=1,completion_ratio=2}}),
                _=>throw new Exception("unexpected request "+path)
            };
        }
    }
    sealed class Endpoint(Func<string,string> respond):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel)
        {
            var path=request.RequestUri!.AbsolutePath;
            if(request.RequestUri.Host!="example.invalid")throw new Exception("unexpected host");
            return Task.FromResult(new HttpResponseMessage {Content=new StringContent(respond(path))});
        }
    }

    static async Task SubAccountTimeouts(Action<bool,string> check)
    {
        const string host="https://example.invalid",email="sample@example.invalid";
        int posts=0;
        var fail="public";
        using var http=new HttpClient(new Endpoint(path=>{
            if(path.Contains("login"))posts++;
            if(path.EndsWith(fail,StringComparison.Ordinal))throw new TaskCanceledException();
            if(fail=="me" && path.EndsWith("login",StringComparison.Ordinal))
                return """{"code":0,"data":{"user":{"id":1},"access_token":"fixture"}}""";
            return path.EndsWith("public",StringComparison.Ordinal)?"""{"code":0,"data":{}}""":
                """{"code":0,"data":{"temp_token":"temporary","requires_2fa":true}}""";
        }));
        var client=new RemoteClient(http,_=>throw new Exception());
        async Task<bool> Timeout(string stage)
        {
            try{await client.SignIn(host,email,"sample",()=>"123456",default);return false;}
            catch(InvalidDataException ex){return ex.Message.Contains(stage+"超时")&&ex.Message.Contains("重试");}
        }
        check(!RemoteClient.ValidEmail("@bad")&&!RemoteClient.ValidEmail("A <a@x>")&&RemoteClient.ValidEmail(email),"local email validation");
        check(await Timeout("读取站点设置")&&posts==0,"settings timeout before submitting password");
        fail="login";
        check(await Timeout("登录账户")&&posts==1,"login timeout never replays password");
        fail="2fa";
        check(await Timeout("核对动态码")&&posts==3,"2FA timeout never replays code");
        try{await client.SignIn(host,email,"sample",()=>null,default);throw new Exception("cancel");}
        catch(RemoteClient.LoginCancelled){check(posts==4,"2FA explicitly cancelled without second POST");}
        try{await client.SignIn(host,email,"sample",()=>"12345x",default);throw new Exception("invalid OTP");}
        catch(InvalidDataException){check(posts==5,"six digits only");}
        fail="me";
        check(await Timeout("核对账户")&&posts==6,"owner timeout has a distinct stage without replay");
        fail="2fa";
        using var stop=new CancellationTokenSource();
        try{await client.SignIn(host,email,"sample",()=>{stop.Cancel();return "123456";},stop.Token);throw new Exception("cancel");}
        catch(OperationCanceledException){check(posts==7,"external cancellation must not post a code or become a timeout");}
    }
}
