using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using static Deck.Rules;

namespace Deck;

internal sealed class GraphRequests(HttpClient http,Func<bool,CancellationToken,Task<string>> token)
{
    internal const string Base="https://graph.microsoft.com/v1.0/me/drive/";
    static Uri Endpoint(string path)
    {
        var uri=new Uri(new Uri(Base),path);
        Require(uri.Scheme=="https" && uri.IsDefaultPort && uri.Host=="graph.microsoft.com" && uri.UserInfo=="" &&
            uri.Fragment=="" && uri.AbsolutePath.StartsWith("/v1.0/",StringComparison.Ordinal),"云端分页地址异常");
        return uri;
    }

    internal async Task<HttpResponseMessage> Send(HttpMethod verb,string path,object? body,CancellationToken ct,string? version=null)
    {
        var url=Endpoint(path);
        bool renewed=false,forceRefresh=false;
        for(int attempt=0;;attempt++)
        {
            using var request=new HttpRequestMessage(verb,url);
            if(version!=null)request.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(version));
            request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",await token(forceRefresh,ct));
            forceRefresh=false;
            if(body!=null)request.Content=JsonContent.Create(body);
            var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
            var code=(int)response.StatusCode;
            if(code==401 && !renewed){response.Dispose();renewed=forceRefresh=true;continue;}
            if((code==429 || code is 500 or 502 or 503 or 504) && attempt<2)
            {
                var retry=response.Headers.RetryAfter;
                var delay=retry?.Delta??(retry?.Date-DateTimeOffset.UtcNow)??TimeSpan.FromSeconds(attempt+1);
                response.Dispose();
                if(delay>TimeSpan.FromSeconds(30))throw new InvalidDataException("OneDrive 正在限流，请稍后重试");
                if(delay>TimeSpan.Zero)await Task.Delay(delay,ct);
                continue;
            }
            if(response.IsSuccessStatusCode || code is 302 or 307)return response;
            response.Dispose();
            throw Status(code);
        }
    }
    static Exception Status(int code)=>code switch
    {
        401=>new InvalidDataException("OneDrive 登录失效，请重新授权"),
        403=>new InvalidDataException("OneDrive 应用文件夹访问被拒绝，请检查授权"),
        404=>new FileNotFoundException("云端项目不存在，请复核同步空间"),
        409 or 412=>new SyncCollisionException(),
        429=>new InvalidDataException("OneDrive 正在限流，请稍后重试"),
        507=>new InvalidDataException("OneDrive 空间不足，请清理后重试"),
        _=>new HttpRequestException("OneDrive 请求失败",null,(HttpStatusCode)code)
    };
    internal static async Task<byte[]> Bytes(HttpResponseMessage response,CancellationToken ct)
    {
        Require(response.Content.Headers.ContentLength is not >SyncFormat.MaxPart,"OneDrive 文件超过大小限制");
        await response.Content.LoadIntoBufferAsync(SyncFormat.MaxPart,ct);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }
    internal async Task<JsonElement> Json(HttpMethod verb,string path,object? body,CancellationToken ct)
    {
        using var response=await Send(verb,path,body,ct);
        Require(response.IsSuccessStatusCode,"OneDrive 返回异常跳转");
        using var doc=JsonDocument.Parse(await Bytes(response,ct),new JsonDocumentOptions{MaxDepth=32});
        return doc.RootElement.Clone();
    }

    // Signed temporary addresses are never logged or sent back to Vue. Use a new unauthenticated message.
    static Uri TransferUri(string? address)
    {
        Require(Uri.TryCreate(address,UriKind.Absolute,out var uri) && uri.Scheme=="https" && uri.IsDefaultPort &&
            uri.UserInfo=="" && uri.Fragment=="" && !uri.IsLoopback &&
            (uri.Host.EndsWith(".1drv.com",StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith(".onedrive.com",StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith(".sharepoint.com",StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith(".files.1drv.com",StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith(".storage.live.com",StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith(".up.1drv.com",StringComparison.OrdinalIgnoreCase)),"OneDrive 临时文件地址不受支持");
        return uri!;
    }
    internal async Task<byte[]> Download(string path,CancellationToken ct)
    {
        using var response=await Send(HttpMethod.Get,path,null,ct);
        if(response.IsSuccessStatusCode)return await Bytes(response,ct);
        using var request=new HttpRequestMessage(HttpMethod.Get,TransferUri(response.Headers.Location?.AbsoluteUri));
        using var file=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        if(file.StatusCode!=HttpStatusCode.OK)throw Status((int)file.StatusCode);
        return await Bytes(file,ct);
    }
    internal async Task Upload(string path,byte[] content,CancellationToken ct)
    {
        Require(content.Length is >0 and <=SyncFormat.MaxPart);
        var options=new System.Collections.Generic.Dictionary<string,string>{{"@microsoft.graph.conflictBehavior","fail"}};
        var session=await Json(HttpMethod.Post,path,new {item=options},ct);
        var destination=TransferUri(session.GetProperty("uploadUrl").GetString());
        using var request=new HttpRequestMessage(HttpMethod.Put,destination);
        request.Content=new ByteArrayContent(content);
        request.Content.Headers.ContentRange=new ContentRangeHeaderValue(0,content.Length-1,content.Length);
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        if(response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created))throw Status((int)response.StatusCode);
        using var doc=JsonDocument.Parse(await Bytes(response,ct));
        Require(doc.RootElement.GetProperty("size").GetInt64()==content.Length,"云端未确认完整写入");
    }
}
