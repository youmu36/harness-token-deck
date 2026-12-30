using System.Net.Http;
using System.Collections.Generic;
using System.Security.Cryptography;


namespace Deck;

internal partial class Shell
{
    Window? loginWindow;
    bool loggingIn;
    record LoginResult(string Status,string Message,WalletCandidate? Candidate=null);
    static readonly LoginResult Cancelled=new("cancelled","已取消登录，原授权保留");
    static LoginResult LoginFailure(Exception ex)
    {
        var message=RemoteClient.Failure(ex);
        return ex switch
        {
            IOException or UnauthorizedAccessException or CryptographicException or Microsoft.Data.Sqlite.SqliteException
                =>new("save","保存授权失败，请检查文件权限后重试"),
            JsonException or KeyNotFoundException or FormatException or InvalidOperationException
                =>new("unsupported","站点响应不兼容，请检查接口支持"),
            HttpRequestException {StatusCode:System.Net.HttpStatusCode.Forbidden}
                =>new("denied","站点拒绝访问，请检查账户权限"),
            HttpRequestException {StatusCode:System.Net.HttpStatusCode.Unauthorized}
                =>new("verification","账户验证未通过，请核对登录信息后重试"),
            HttpRequestException {StatusCode:System.Net.HttpStatusCode.NotFound}
                =>new("unsupported","站点不支持此登录接口，请核对站点地址"),
            HttpRequestException {StatusCode:System.Net.HttpStatusCode.TooManyRequests}
                =>new("network","站点请求过于频繁，请稍后重试"),
            HttpRequestException=>new("network",message+"，请检查网络后重试"),
            _ when message.Contains("超时")=>new("timeout",message),
            _ when message.Contains("权限") || message.Contains("停用")=>new("denied",message),
            _ when message.Contains("验证") || message==LoginRequired=>new("verification",message),
            _ when message.Contains("不支持") || message.Contains("站点数据不完整")=>new("unsupported",message),
            _ when message.Contains("网络") || message.Contains("请求过于频繁")=>new("network",message),
            _=>new("failed",message)
        };
    }
    async Task<LoginResult> StartLogin(string provider,string host,string kind,int request,string? profileMode=null)
    {
        if(loggingIn)
        {
            if(loginWindow is {IsVisible:true})loginWindow.Activate();
            return new("busy","已有登录正在进行，请先完成或取消");
        }
        loggingIn=true;
        void Progress(string text)=>Post(new {login=new {provider,request,text}});
        try
        {
            await Task.Yield();
            Rules.Require(kind is "New API" or "sub2api 账户","此站点不支持网页登录");
            return await WebLogin(provider,host,kind,Progress,profileMode);
        }
        catch(Exception ex){return LoginFailure(ex);}
        finally{loggingIn=false;loginWindow=null;}
    }
    const string LoginRequired="请在远程账户中重新登录 sub2api 网页";
}
