using Deck;
using System.Net;
using System.Text.Json;

static class RenewalChecks
{
    const string Origin="https://renew.invalid";
    sealed class Site(bool sub):HttpMessageHandler
    {
        public int Refreshes,Denied;
        public string Fault="";
        public bool RejectFirst;
        public bool WrongOwner;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var uri=request.RequestUri!;
            if(uri.GetLeftPart(UriPartial.Authority)!=Origin)throw new Exception("unexpected site");
            var path=uri.AbsolutePath;
            HttpResponseMessage Reply(object payload)=>new(){Content=new StringContent(JsonSerializer.Serialize(payload))};
            HttpResponseMessage Ok(object data)=>sub?Reply(new{code=0,data}):Reply(new{success=true,data});
            if(path=="/api/status")
                return Fault=="public"?new(HttpStatusCode.Unauthorized):Ok(new{quota_per_unit=100});
            if(request.Method==HttpMethod.Post)
            {
                if(path!=(sub?"/api/v1/auth/refresh":"/api/user/auth/refresh"))throw new Exception("only official renewal allowed");
                Interlocked.Increment(ref Refreshes);
                await Task.Delay(30,ct);
                if(Fault=="renew-denied")return new(HttpStatusCode.Unauthorized);
                if(Fault=="renew-busy")return new(HttpStatusCode.BadGateway);
                if(Fault=="renew-verify")return Challenge();
                return Ok(new{access_token="updated",expires_in="3600"});
            }
            var access=request.Headers.Authorization?.Parameter;
            if(Fault=="challenge")return Challenge();
            if(Fault=="forbidden")return new(HttpStatusCode.Forbidden);
            if(Fault=="html")return new(HttpStatusCode.Unauthorized){Content=new StringContent("<html>verification</html>",null,"text/html")};
            if(Fault=="business")return Reply(new{success=false,message="service unavailable"});
            if(RejectFirst && access=="initial" || Fault=="repeat" && path.EndsWith("/groups"))
            {
                Interlocked.Increment(ref Denied);
                if(Fault=="json")return sub?Reply(new{code=401}):Reply(new{success=false,message="登录已失效"});
                return new(HttpStatusCode.Unauthorized);
            }
            var id=WrongOwner && access=="updated"?8:7;
            return path switch
            {
                "/api/user/self"=>Ok(new{id,quota=500,status=1}),
                "/api/v1/auth/me"=>Ok(new{id,balance=5,status="active"}),
                "/api/user/self/groups"=>Ok(new{normal=new{ratio=2}}),
                _=>throw new Exception("unexpected account read")
            };
        }
        static HttpResponseMessage Challenge()
        {
            var response=new HttpResponseMessage(HttpStatusCode.Forbidden);
            response.Headers.Add("cf-mitigated","challenge");
            return response;
        }
    }

    public static async Task Run(Action<bool,string> check)
    {
        foreach(var sub in new[]{false,true})
        {
            var site=new Site(sub);
            using var http=new HttpClient(site);
            string raw="";
            int saves=0;
            RemoteClient NewClient()=>new(http,_=>raw,saveGrant:(_,grant)=>{raw=grant;saves++;});
            var client=NewClient();
            var binding=new Binding("b","p",sub?"sub2api 账户":"New API",Origin,sub?null:"7","USD",
                Last:sub?new(10,5,AccountId:7):null);
            async Task Login(long? expiry=null)
            {
                site.RejectFirst=false;site.Fault="";site.WrongOwner=false;
                var json=JsonSerializer.SerializeToElement(new{user=new{id=7},access_token="initial",
                    refresh_token=sub?"renew":null,access_expires_at=expiry});
                raw=sub?await client.CompleteSubWebLogin(Origin,json,default):
                    (await client.CompleteNewApiWebLogin(Origin,json,null,"renew",default)).Grant;
                site.Refreshes=site.Denied=saves=0;
                client=NewClient();
            }
            async Task<Exception> Failure(Func<Task> action)
            {
                try{await action();}
                catch(Exception ex) when(ex is InvalidDataException or HttpRequestException){return ex;}
                throw new Exception("expected a rejected request");
            }
            var name=binding.Kind;
            await Login();
            site.RejectFirst=true;
            var reads=Enumerable.Range(0,3).Select(_=>client.Query(binding,default)).ToArray();
            if(!sub)await client.Groups(binding,default);
            await Task.WhenAll(reads);
            check(reads.All(t=>t.Result.Balance==5) && site.Refreshes==1 && saves==1 && site.Denied>=1 &&
                (await NewClient().Query(binding,default)).Balance==5 && site.Refreshes==1,
                name+" missing expiry, concurrent 401s share one renewal, reloaded grant works");
            await Login(DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeMilliseconds());
            site.RejectFirst=true;site.Fault="json";
            check((await client.Query(binding,default)).Balance==5 && saves==1 && site.Denied==1,
                name+" early expiry in a successful HTTP response renews once");
            await Login(DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds());
            check((await client.Query(binding,default)).Balance==5 && site.Denied==0 && saves==1 && site.Refreshes==1,
                name+" millisecond expiry triggers preemptive renewal");
            await Login();
            var original=raw;
            foreach(var fault in sub?new[]{"forbidden","challenge","html"}:new[]{"forbidden","challenge","html","public","business"})
            {
                site.Fault=fault;
                client=NewClient();
                var failure=await Failure(()=>client.Query(binding,default));
                check(!RemoteClient.Unauthorized(failure) && raw==original && saves==0 && site.Refreshes==0 &&
                    failure.Message!=RemoteClient.NewLoginRequired && failure.Message!=RemoteClient.SubLoginRequired,
                    name+" "+fault+" leaves credentials intact without requesting renewal");
            }
            foreach(var fault in new[]{"renew-denied","renew-busy","renew-verify","wrong-owner"})
            {
                site.Fault=fault;site.RejectFirst=true;site.WrongOwner=fault=="wrong-owner";site.Refreshes=0;
                var failure=await Failure(()=>client.Query(binding,default));
                check(!RemoteClient.Unauthorized(failure) && raw==original && saves==0 && site.Refreshes==1,
                    name+" "+fault+" never overwrites or revokes a verified grant");
            }
            await Login();
            site.RejectFirst=true;site.Fault="renew-busy";
            await Task.WhenAll(Enumerable.Range(0,3).Select(_=>Failure(()=>client.Query(binding,default))));
            check(site.Refreshes==1 && saves==0,name+" concurrent failures share one failed renewal");
            if(!sub)
            {
                await Login();
                site.Fault="repeat";
                await Failure(()=>client.Groups(binding,default));
                check(site.Refreshes==1 && site.Denied==2 && saves==1,"persistent rejection never loops through renewal");
            }
        }
    }
}
