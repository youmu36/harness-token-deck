using System.Collections.Generic;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using static Deck.Rules;

namespace Deck;

internal partial class Shell
{
    static async Task<(JsonElement Available,JsonElement Rates)> ReadGroups(CoreWebView2 web,string site,CancellationToken ct,bool parallel=false)
    {
        if(parallel)
        {
            var pair=Task.WhenAll(SiteGet(web,site,"/groups/available",ct),SiteGet(web,site,"/groups/rates",ct));
            try{var both=await pair;return (both[0],both[1]);}
            catch(Exception) when(!ct.IsCancellationRequested && pair.Exception?.InnerExceptions.All(e=>
                e is InvalidDataException && e.Message is LoginRequired or "站点请求过于频繁，请稍后重试")==true)
            {await Task.Delay(600,ct);}
        }
        var available=await SiteGet(web,site,"/groups/available",ct);
        var rates=await SiteGet(web,site,"/groups/rates",ct);
        return (available,rates);
    }

    // Invoke the site's own HTTP client in its existing module graph. It handles authentication,
    // expiry and renewal. Never read browser storage, request headers or an auth/login response.
    // Match only the GET we issued, even if the site prefetches the same resource at the same time.
    static async Task<JsonElement> SiteGet(CoreWebView2 web,string site,string path,CancellationToken ct)
    {
        Require(SubKeys.SameOrigin(site,web.Source) && new Uri(web.Source).AbsolutePath.TrimEnd('/')!="/login",LoginRequired);
        var mark=Guid.NewGuid().ToString("N");
        var request=path+(path.Contains('?')?"&":"?")+"_deck="+mark;
        var endpoint=new Uri(site+"/api/v1"+request);
        var result=new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Navigated(object? sender,CoreWebView2SourceChangedEventArgs e)
        {
            if(!SubKeys.SameOrigin(site,web.Source) || new Uri(web.Source).AbsolutePath.TrimEnd('/')=="/login")
                result.TrySetException(new InvalidDataException(LoginRequired));
        }
        async void Response(object? sender,CoreWebView2WebResourceResponseReceivedEventArgs e)
        {
            try
            {
                if(result.Task.IsCompleted || ct.IsCancellationRequested || e.Request.Method!="GET" ||
                   !SubKeys.SameOrigin(site,e.Request.Uri) || !SubKeys.SameOrigin(site,web.Source))return;
                var uri=new Uri(e.Request.Uri);
                if(uri.AbsolutePath!=endpoint.AbsolutePath || System.Web.HttpUtility.ParseQueryString(uri.Query)["_deck"]!=mark)return;
                if(e.Response.StatusCode==401)return; // The site's client can refresh and retry.
                if(e.Response.StatusCode==404 && path.StartsWith("/keys/",StringComparison.Ordinal))
                    throw new InvalidDataException("密钥已失效或不再使用固定分组");
                Require(e.Response.StatusCode!=429,"站点请求过于频繁，请稍后重试");
                if(e.Response.StatusCode==403)throw new InvalidDataException("无法读取站点数据，请检查账户权限");
                if(e.Response.StatusCode==404)throw new InvalidDataException("站点不支持此接口，请核对站点地址");
                Require(e.Response.StatusCode==200,"站点请求失败，请检查网络后重试");
                using var stream=await e.Response.GetContentAsync().WaitAsync(ct);
                const int limit=4*1024*1024;
                Require(stream!=null && (!stream.CanSeek || stream.Length<=limit),"站点响应过大");
                using var content=new System.Net.Http.StreamContent(stream!);
                await content.LoadIntoBufferAsync(limit,ct);
                using var doc=await JsonDocument.ParseAsync(await content.ReadAsStreamAsync(ct),cancellationToken:ct).ConfigureAwait(false);
                Require(doc.RootElement.GetProperty("code").GetInt32()==0,LoginRequired);
                result.TrySetResult(doc.RootElement.Clone());
            }
            catch(Exception ex){result.TrySetException(ex is InvalidDataException?ex:new InvalidDataException("站点数据不完整，请重新加载"));}
        }
        web.WebResourceResponseReceived+=Response;
        web.SourceChanged+=Navigated;
        try
        {
            var script=$$"""
                (()=>{
                  if(location.origin!=={{JsonSerializer.Serialize(site)}})return false;
                  const entry=Array.from(document.scripts).find(s=>s.type==='module'&&s.src&&new URL(s.src).origin===location.origin);
                  if(!entry)return false;
                  const key='deck{{mark}}';
                  import(entry.src).then(module=>{
                    const clients=Object.values(module).filter(c=>typeof c?.get==='function'&&
                      typeof c.defaults?.baseURL==='string'&&new URL(c.defaults.baseURL,location.href).href.replace(/\/$/,'')===location.origin+'/api/v1');
                    if(clients.length!==1){window[key]='unsupported';return}
                    return clients[0].get({{JsonSerializer.Serialize(request)}}).catch(e=>{window[key]=e?.status===401?'expired':'failed'});
                  }).catch(()=>{window[key]='unsupported'});
                  return true;
                })()
                """;
            Require(await web.ExecuteScriptAsync(script).WaitAsync(ct)=="true","站点登录页尚未就绪，请稍后再试");
            while(!result.Task.IsCompleted)
            {
                if(await Task.WhenAny(result.Task,Task.Delay(350,ct))==result.Task)break;
                ct.ThrowIfCancellationRequested();
                var error=await web.ExecuteScriptAsync($"window.deck{mark}").WaitAsync(ct);
                if(result.Task.IsCompleted)break;
                if(error=="\"expired\"")throw new InvalidDataException(LoginRequired);
                if(error=="\"unsupported\"")throw new InvalidDataException("站点不支持此网页登录方式，请使用账户访问令牌");
                if(error=="\"failed\"")throw new InvalidDataException("站点请求失败，请检查网络或重新登录");
            }
            return await result.Task;
        }
        finally
        {
            web.WebResourceResponseReceived-=Response;
            web.SourceChanged-=Navigated;
        }
    }
}
