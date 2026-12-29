using Deck;
using System.Net;
using System.Text.Json;

static class AccountLoginChecks
{
    const string Site="https://new.invalid";
    public static async Task Run(Action<bool,string> check)
    {
        await RenewalChecks.Run(check);
        var server=new SiteHandler();
        using var http=new HttpClient(server);
        string saved="";
        int saves=0;
        var client=new RemoteClient(http,_=>saved,saveGrant:(_,grant)=>{saved=grant;saves++;});
        var account=new Binding("fixture","p","New API",Site,"17","USD");
        async Task Reject(Func<Task> action,string reason)
        {
            try {await action();throw new Exception("Not rejected: "+reason);}
            catch(InvalidDataException ex){check(!ex.Message.Contains("fixture-private"),reason);}
        }
        var challenge=JsonSerializer.SerializeToElement(new{id=17,require_2fa=true});
        await Reject(()=>client.CompleteNewApiWebLogin(Site,challenge,"pending",null,default),"incomplete second factor cannot authorize");
        var verified=JsonSerializer.SerializeToElement(new{id=17,password="fixture-private"});
        var initial=await client.CompleteNewApiWebLogin(Site,verified,"verified",null,default);
        saved=initial.Grant;
        check(initial.User=="17" && !saved.Contains("fixture-private") && !saved.Contains("password"),
            "legacy web response retains only the verified grant");
        check((await client.Query(account,default)).Balance==3 && (await client.Groups(account,default)).Single().Factor==2,
            "cookie login supports balance and groups");
        check((await client.Tokens(account,[],default)).Single().Id==42 &&
            (await client.ModelPrices(account,default)).Models.Length==1,"authenticated alias and price reads");
        await client.ModelPrices(RemoteClient.PublicPrices(Site),default);
        check(server.Anonymous==1,"same-origin public pricing stays anonymous");
        await Reject(()=>client.Groups(account with {Address="https://other.invalid"},default),"reject grant reuse on another site");
        await Reject(()=>client.Groups(account with {User="7"},default),"reject grant reuse for another owner");
        server.WrongOwner=true;
        await Reject(()=>client.CompleteNewApiWebLogin(Site,verified,"verified",null,default),"reject a different profile owner");
        server.WrongOwner=false;
        server.Deny=true;
        await Reject(()=>client.Query(account,default),"expired interactive session requires explicit re-login");
        server.Deny=false;
        var web=JsonSerializer.SerializeToElement(new{user=new{id=17},access_token="temporary",access_expires_at=1,
            session=new{sid="browser-session"}});
        saved=(await client.CompleteNewApiWebLogin(Site,web,null,"initial",default)).Grant;
        var restarted=new RemoteClient(http,_=>saved,saveGrant:(_,grant)=>{saved=grant;saves++;});
        var balances=await Task.WhenAll(Enumerable.Range(0,3).Select(_=>restarted.Query(account,default)));
        check(balances.All(r=>r.Balance==3) && server.Refreshes==1 && saves==1 &&
            !saved.Contains("password"),"browser session reloads and rotates once after restart");
        var token=new RemoteClient(http,_=>"temporary");
        check((await token.Query(account,default)).Balance==3 && (await token.Groups(account,default)).Single().Factor==2,
            "manual access token uses the same balance and rate endpoints");
    }

    sealed class SiteHandler : HttpMessageHandler
    {
        public bool WrongOwner, Deny;
        public int Refreshes, Anonymous;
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
            if(path=="/api/status" && bearer==null && owner==null && cookie==null)
                return Reply(new{quota_per_unit=100});
            if(r.Method==HttpMethod.Post)
            {
                if(path!="/api/user/auth/refresh" || cookie!="new_api_refresh=initial" || owner!=null || bearer!=null ||
                    !r.Headers.TryGetValues("X-Auth-Session",out var session) || session.Single()!="browser-session")
                    throw new Exception("unexpected authentication attempt");
                Refreshes++;
                await Task.Delay(25,token);
                return Reply(new{user=new{id=17},access_token="renewed",
                    access_expires_at=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+3600,session=new{sid="browser-session"}},
                    "new_api_refresh=next; Path=/api/user/auth");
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
}
