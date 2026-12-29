#if DEBUG
using Microsoft.Web.WebView2.Core;
using System.Collections.Generic;
namespace Deck;

internal partial class Shell
{
    static bool earlyEnabled;
    static int owners;
    static int loginLoads,lookupLoads,lists,details,noise,unexpected,rateLoads;
    static void MockKeysPage(CoreWebView2 web,string site)
    {
        Rules.Require(site=="https://keys.invalid");
        web.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
        web.WebResourceRequested+=(_,e)=>{
            var uri=new Uri(e.Request.Uri);
            var path=uri.AbsolutePath;
            var query=System.Web.HttpUtility.ParseQueryString(uri.Query);
            if(path=="/login")loginLoads++;
            if(path=="/api/v1/auth/me")owners++;
            if(path=="/key-usage")lookupLoads++;
            if(path=="/api/v1/keys" && query["status"]=="active")noise++;
            else if(path=="/api/v1/keys")lists++;
            if(path=="/api/v1/keys/22")details++;
            if(path=="/api/v1/groups/rates")rateLoads++;
            if(path=="/api/v1/groups/available")availableLoads++;
            if(path=="/keys" || e.Request.Method!="GET")unexpected++;
            var body=path switch
            {
                "/login" or "/key-usage"=>"""
                    <html><body><script type="module" src="/index.js"></script></body></html>
                    """,
                "/index.js"=>"""
                    if(location.pathname==='/login')await new Promise(resolve=>setTimeout(resolve,650));
                    if(location.pathname==='/login')history.replaceState({},'',new URLSearchParams(location.search).get('redirect'));
                    export const f={defaults:{baseURL:'/api/v1'},async get(path){
                      if(path.startsWith('/keys?page=1&'))await fetch('/api/v1/keys?page=1&status=active');
                      let r=await fetch('/api/v1'+path);
                      if(r.status===401)r=await fetch('/api/v1'+path);
                      if(!r.ok)throw {status:r.status};
                      return r.json();
                    }};
                    """,
                "/api/v1/auth/me"=>"""{"code":0,"data":{"id":81,"status":"active"}}""",
                "/api/v1/keys" when query["status"]=="active"=>"""
                    {"code":0,"data":{"total":1,"page":1,"items":[{"user_id":81,"id":22,"name":"sidebar","status":"active","group_id":7}]}}
                    """,
                "/api/v1/keys" when query["page"]=="1"=>"""
                    {"code":0,"data":{"total":2,"page":1,"items":[{"user_id":81,"id":21,"name":"unused","status":"inactive"}]}}
                    """,
                "/api/v1/keys"=>"""
                    {"code":0,"data":{"total":2,"page":2,"items":[{"user_id":81,"id":22,"name":"网页别名","key":"sk-abcd0000001234","status":"active","group_id":7,"group":{"id":7}}]}}
                    """,
                "/api/v1/keys/22"=>"""{"code":0,"data":{"user_id":81,"id":22,"name":"网页别名","key":"sk-abcd0000001234","status":"active","group_id":7}}""",
                "/api/v1/keys/23"=>"""{"code":0,"data":{"user_id":81,"id":23,"name":"另一把","status":"active","group_id":7}}""",
                "/api/v1/groups/available"=>"""{"code":0,"data":[{"id":7,"name":"演示组","rate_multiplier":1.5}]}""",
                "/api/v1/groups/rates"=>"""{"code":0,"data":{"7":0.35}}""",
                _=>""
            };
            var mime=path switch{"/login" or "/key-usage"=>"text/html","/index.js"=>"text/javascript",_=>"application/json"};
            var status=body==""?404:path=="/api/v1/groups/rates" && rateLoads==1?401:200;
            if(path=="/api/v1/groups/rates" && rateLimited){status=429;rateLimited=false;}
            e.Response=web.Environment.CreateWebResourceResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body)),
                status,"OK","Content-Type: "+mime+"; charset=utf-8\r\nCache-Control: no-store");
        };
    }
    sealed class FixtureHandler : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request,CancellationToken token)
        {
            if(request.RequestUri!.Host=="new.invalid" && verifyBalance && request.RequestUri.AbsolutePath=="/api/user/self")
            {
                var challenge=new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Forbidden);
                challenge.Headers.Add("cf-mitigated","challenge");
                return Task.FromResult(challenge);
            }
            if(request.RequestUri.Host=="new.invalid" && denyBalance && request.RequestUri.AbsolutePath=="/api/user/self")
                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized));
            if(request.RequestUri!.Host=="new.invalid" && failBalance)
                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.BadGateway));
            if(request.RequestUri.Host=="sub.invalid")
            {
                if(request.Headers.Authorization?.Parameter is not ("browser-sub" or "fixture-token" or "sample"))
                    throw new Exception("expected account grant");
                object sub=request.RequestUri.AbsolutePath switch
                {
                    "/api/v1/channels/available"=>new[] {new {name="兼容平台",platforms=new[] {new {platform="openai",supported_models=new[] {
                        new {name="GLM-5",pricing=new {billing_mode="token",input_price=.000001123456m,output_price=.000004m,
                            cache_read_price=.0000001m, intervals=new[]{new {min_tokens=64000,input_multiplier=2,output_price=.000008m}}}}
                    }}}}},
                    "/api/v1/auth/me"=>new {id=81,status="active",balance=17.5m},
                    "/api/v1/groups/available"=>new[]{new {id=7,name="演示组",rate_multiplier=1.5m}},
                    "/api/v1/groups/rates"=>new Dictionary<string,decimal>{{"7",.35m}},
                    "/api/v1/keys"=>new {total=1,items=new[]{new {id=22,user_id=81,name="网页别名",status="active",group_id=7}}},
                    "/api/v1/keys/22"=>new {id=22,user_id=81,name="网页别名",status="active",group_id=7},
                    "/api/v1/payment/orders/my" or "/api/v1/redeem/history"=>new {total=0,items=Array.Empty<object>()},
                    _=>throw new Exception("unexpected sub2api route")
                };
                return Task.FromResult(new System.Net.Http.HttpResponseMessage {Content=new System.Net.Http.StringContent(JsonSerializer.Serialize(new {code=0,data=sub}))});
            }
            if(request.RequestUri.Host=="catalog.invalid" && (request.Headers.Authorization!=null || request.Headers.Contains("New-Api-User")))
                throw new Exception("unexpected account headers");
            if(request.RequestUri.Host=="html.invalid")
                return Task.FromResult(new System.Net.Http.HttpResponseMessage {Content=new System.Net.Http.StringContent("<html>Home</html>")});
            if(request.RequestUri.Host=="private.invalid")
                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized));
            var names=Enumerable.Range(1,36).Select(i=>"测试分组 "+i).ToArray();
            object data=request.RequestUri!.AbsolutePath switch
            {
                "/api/user/login"=>new {id=22},
                "/api/status"=>new {quota_per_unit=500000,turnstile_check=request.RequestUri.Host=="new-web.invalid"},
                "/api/pricing"=>new object[]{
                    new {model_name="gpt-sample",quota_type=0,model_ratio=1,completion_ratio=5,cache_ratio=.1m},
                    new {model_name="claude-test",quota_type=0,model_ratio=1.5m,completion_ratio=5,cache_ratio=.1m,create_cache_ratio=1.25m},
                    new {model_name="gpt-night",quota_type=0,billing_mode="tiered_expr",billing_expr="(tier('base',p*2+c*8)) * (hour('Asia/Shanghai') < 8 ? .5 : 1)"},
                    new {model_name="example-image",quota_type=1,model_price=.01m}
                },
                "/api/user/self"=>new {id=22,quota=5000000,used_quota=0},
                "/api/user/self/groups"=>names.ToDictionary(n=>n,n=>new {ratio=.8m}),
                "/api/token/"=>names.Select((name,i)=>new {id=i+1,name="示例别名 "+(i+1),group=name}).ToArray(),
                "/api/token/36"=>new {id=36,name="示例别名 36",group=names.Last()},
                _=>throw new Exception("unexpected request")
            };
            var response=new System.Net.Http.HttpResponseMessage {Content=new System.Net.Http.StringContent(JsonSerializer.Serialize(new {success=true,data}))};
            if(request.RequestUri.AbsolutePath=="/api/user/login")
                response.Headers.Add("Set-Cookie","session=fixture; Path=/; Secure; HttpOnly");
            return Task.FromResult(response);
        }
    }
    static RemoteClient FixtureClient()=>new(new System.Net.Http.HttpClient(new FixtureHandler()),_=>"sample");

    static void MockAccountPage(CoreWebView2 web,string site)
    {
        web.AddWebResourceRequestedFilter(site+"/*",CoreWebView2WebResourceContext.All);
        web.WebResourceRequested+=(_,e)=>{
            var path=new Uri(e.Request.Uri).AbsolutePath;
            var body=path switch
            {
                "/login" when site=="https://sub.invalid"=>"""
                    <html><body><script>
                    setTimeout(async()=>{
                      await fetch('/api/v1/auth/login',{method:'POST'});
                      await fetch('/api/v1/auth/login/2fa',{method:'POST'});
                      history.replaceState({},'', '/dashboard');
                    },650);
                    </script></body></html>
                    """,
                "/api/v1/auth/login"=>"""{"code":0,"data":{"requires_2fa":true,"temp_token":"temporary"}}""",
                "/api/v1/auth/login/2fa"=>"""{"code":0,"data":{"user":{"id":81},"access_token":"browser-sub","refresh_token":"renew-sub","expires_in":3600}}""",
                "/login"=>"""
                    <html><body><script>
                    setTimeout(async()=>{
                      await fetch('/api/user/login?turnstile=fixture',{method:'POST'});
                      await fetch('/api/user/login/2fa',{method:'POST'});
                      history.replaceState({},'', '/console');
                    },650);
                    </script></body></html>
                    """,
                "/api/user/login"=>"""{"success":true,"data":{"require_2fa":true,"id":22}}""",
                "/api/user/login/2fa"=>"""
                    {"success":true,"data":{"user":{"id":22},"access_token":"browser-fixture","access_expires_at":2000000000,"session":{"sid":"browser-session"}}}
                    """,
                _=>"",
            };
            var headers=path=="/login"?"Content-Type: text/html":"Content-Type: application/json";
            if(path=="/api/user/login/2fa")headers+="\r\nSet-Cookie: new_api_refresh=browser-refresh; Path=/api/user/auth; Secure; HttpOnly";
            e.Response=web.Environment.CreateWebResourceResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body)),
                body==""?404:200,"OK",headers);
        };
    }
}
#endif
