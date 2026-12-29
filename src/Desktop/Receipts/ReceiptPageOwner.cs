using Microsoft.Web.WebView2.Core;
using static Deck.Rules;

namespace Deck;

internal partial class Shell
{
    // A bearer-based site makes its own authenticated profile request. Inspect only
    // the same-origin profile result in this private window, never the request headers,
    // login response, page storage or the wallet's background credentials.
    sealed class ReceiptPageOwner(CoreWebView2 web,string site,ReceiptContext scope):IDisposable
    {
        readonly bool sub=scope.Binding.Kind=="sub2api 账户";
        const string Mismatch="网页账户与钱包不符，请切换到绑定的账户后重试";
        const string Unavailable="未取得有效账户资料。请在此窗口登录，打开个人资料或重新加载记录页后重试";
        Task<bool?>? profile;
        int generation;
        int? collecting;
        string? probe;
        TaskCompletionSource<bool?>? response;

        public void Start()
        {
            web.NavigationStarting+=Navigate;
            web.WebResourceResponseReceived+=Received;
        }
        public void Dispose()
        {
            web.NavigationStarting-=Navigate;
            web.WebResourceResponseReceived-=Received;
            Reset();
        }
        void Navigate(object? sender,CoreWebView2NavigationStartingEventArgs e)=>Reset();
        void Reset()
        {
            generation++;
            profile=null;
            response?.TrySetResult(null);
        }
        public void Begin()=>collecting=generation;
        void Received(object? sender,CoreWebView2WebResourceResponseReceivedEventArgs e)
        {
            if(!SubKeys.SameOrigin(site,e.Request.Uri))return;
            var uri=new Uri(e.Request.Uri);
            var path=uri.AbsolutePath.TrimEnd('/');
            if(path is "/api/user/logout" or "/api/v1/auth/logout" ||
                e.Request.Method=="POST" && (path.StartsWith("/api/user/login",StringComparison.Ordinal) ||
                path.StartsWith("/api/v1/auth/login",StringComparison.Ordinal) || path=="/api/user/passkey/login/finish"))
            {Reset();return;}
            if(e.Request.Method!="GET" || path!=(sub?"/api/v1/auth/me":"/api/user/self") ||
                !SubKeys.SameOrigin(site,web.Source))return;
            if(sub && uri.Query.StartsWith("?_deck=",StringComparison.Ordinal))return; // SiteGet consumes this stream.
            if(probe!=null && System.Web.HttpUtility.ParseQueryString(uri.Query)["_deck"]==probe && response is {} current)
                _=CompleteProbe(current,e.Response);
            else profile=Compare(e.Response);
        }
        async Task CompleteProbe(TaskCompletionSource<bool?> current,CoreWebView2WebResourceResponseView res)=>
            current.TrySetResult(await Compare(res));

        async Task<bool?> Compare(CoreWebView2WebResourceResponseView res)
        {
            try
            {
                if(res.StatusCode!=200)return null;
                const int limit=1024*1024;
                using var stream=await res.GetContentAsync();
                if(stream==null || stream.CanSeek && stream.Length>limit)return null;
                using var content=new System.Net.Http.StreamContent(stream);
                await content.LoadIntoBufferAsync(limit);
                using var doc=await JsonDocument.ParseAsync(await content.ReadAsStreamAsync());
                return Compare(doc.RootElement);
            }
            catch(Exception){return null;}
        }
        bool? Compare(JsonElement root)
        {
            if(root.ValueKind!=JsonValueKind.Object ||
                (sub ? !root.TryGetProperty("code",out var code) || code.ToString()!="0" :
                    !root.TryGetProperty("success",out var ok) || ok.ValueKind!=JsonValueKind.True) ||
                !root.TryGetProperty("data",out var data) || data.ValueKind!=JsonValueKind.Object)return null;
            var user=data.TryGetProperty("user",out var nested)?nested:data;
            if(user.ValueKind!=JsonValueKind.Object || !user.TryGetProperty("id",out var id) ||
                id.ValueKind is not (JsonValueKind.Number or JsonValueKind.String))return null;
            var value=id.ToString();
            if(value.Length is 0 or >20 || !value.All(char.IsAsciiDigit) || value.All(c=>c=='0'))return null;
            return value==scope.Owner;
        }

        public async Task Verify(CancellationToken cancel)
        {
            void CheckPage()=>Require(collecting==generation && SubKeys.SameOrigin(site,web.Source) &&
                new Uri(web.Source).AbsolutePath.TrimEnd('/')!="/login","记录页或登录状态已变化，请重新核对");
            CheckPage();
            var current=profile;
            var matches=current==null?null:await current.WaitAsync(cancel);
            // No observed profile on this route. Let the site's own same-origin API
            // client request it if available, falling back to the classic cookie flow.
            if(matches==null)
            {
                if(sub)matches=Compare(await SiteGet(web,site,"/auth/me",cancel));
                else
                {
                    probe=Guid.NewGuid().ToString("N");
                    response=new(TaskCreationOptions.RunContinuationsAsynchronously);
                    try
                    {
                        var script=$$"""
                            (() => {
                              if(location.origin!=={{JsonSerializer.Serialize(site)}})return false;
                              const path='/api/user/self?_deck={{probe}}';
                              const session=()=>fetch(path,{credentials:'same-origin',redirect:'error',cache:'no-store',
                                headers:{'New-Api-User':{{JsonSerializer.Serialize(scope.Owner)}} } }).then(r=>r.json()).catch(()=>{});
                              const entry=Array.from(document.scripts).find(s=>s.type==='module'&&s.src&&new URL(s.src).origin===location.origin);
                              if(!entry){session();return true;}
                              import(entry.src).then(module=>{
                                const clients=Object.values(module).filter(c=>typeof c?.get==='function'&&
                                  typeof c.defaults?.baseURL==='string'&&
                                  [location.origin,location.origin+'/api'].includes(
                                    new URL(c.defaults.baseURL||'/',location.origin).href.replace(/\/$/,'')));
                                if(clients.length!==1)return session();
                                const client=clients[0];
                                const prefix=new URL(client.defaults.baseURL||'/',location.origin).pathname.replace(/\/$/,'');
                                return client.get(path.slice(prefix.length)).catch(()=>{});
                              }).catch(session);
                              return true;
                            })()
                            """;
                        Require(await web.ExecuteScriptAsync(script).WaitAsync(cancel)=="true",Unavailable);
                        matches=await response.Task.WaitAsync(TimeSpan.FromSeconds(12),cancel);
                    }
                    catch(TimeoutException){throw new InvalidDataException("账户资料查询超时，请检查网络后重试");}
                    finally{probe=null;response=null;}
                }
            }
            // Never let a second response turn a mismatched first owner into a pass.
            while(matches!=false && profile!=null && current!=profile)
            {
                current=profile;
                matches=await current.WaitAsync(cancel);
            }
            CheckPage();
            Require(matches!=null,Unavailable);
            Require(matches==true,Mismatch);
        }
    }
}
