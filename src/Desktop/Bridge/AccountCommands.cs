using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using System.Collections.Generic;
using System.Net.Http;

namespace Deck;

internal partial class Shell
{
    async Task<object?> AccountCommands(string method,JsonElement a)
    {
        object? answer;
        switch(method)
        {
            case "groupKey":
                await Task.Yield();
                answer=Connect(a.GetProperty("provider").GetString()!,"","",null,a.GetProperty("group").GetString());break;
            case "subLogin" or "webLogin" or "newApiLogin":
                answer=await StartLogin(a.GetProperty("provider").GetString()!,a.GetProperty("host").GetString()!,
                    method=="webLogin",a.GetProperty("request").GetInt32(),method=="newApiLogin");break;
            case "cancelEmailLogin":
                if(emailRequestId==a.GetProperty("request").GetInt32())emailRequest?.Cancel();
                answer=true;break;
            case "webLogout":
                Rules.Require(!loggingIn,"请先完成或取消登录");
                var owner=a.GetProperty("provider").GetString()!;
                var before=ledger.WebAccount(owner);
                ledger.SetWebAccount(owner,before,null);
                if(before!=null)QueueProfileCleanup(before.Id,"已解除授权，旧档案清理待重试");
                answer=true;break;
            case "changeState":
                Rules.Require(!loggingIn,"请先完成或取消登录");
                var previousWeb=ledger.WebAccount(a.GetProperty("provider").GetString()!);
                answer=await Work(()=>Dispatch(method,a));
                if(previousWeb!=null && ledger.WebAccount(previousWeb.Provider)!=previousWeb)QueueProfileCleanup(previousWeb.Id,"已解除授权，旧档案清理待重试");
                break;
            case "bind":
                Rules.Require(!loggingIn,"请先完成或取消登录");
                await Task.Yield();
                if(a.TryGetProperty("keyGroup",out var reuse) && reuse.GetString() is {Length:>0} keyGroup)
                {
                    answer=Reuse(a.GetProperty("provider").GetString()!,a.GetProperty("kind").GetString()!,a.GetProperty("host").GetString()!,keyGroup);
                    break;
                }
                answer=Connect(a.GetProperty("provider").GetString()!,a.GetProperty("kind").GetString()!,a.GetProperty("host").GetString()!,a.GetProperty("user").GetString());break;
            default: throw new InvalidDataException("未知操作");
        }
        return answer;
    }
}
