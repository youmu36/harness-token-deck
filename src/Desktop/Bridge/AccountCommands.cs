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
                answer=ConnectGroup(a.GetProperty("provider").GetString()!,a.GetProperty("group").GetString()!);break;
            case "webLogin":
                answer=await StartLogin(a.GetProperty("provider").GetString()!,a.GetProperty("host").GetString()!,
                    a.GetProperty("kind").GetString()!,a.GetProperty("request").GetInt32(),new QueryArgs(a).Opt("profileMode"));break;
            case "unbind":
            case "changeState":
                Rules.Require(!loggingIn,"请先完成或取消登录");
                var provider=a.GetProperty("provider").GetString()!;
                var profile=ledger.Remote(provider)?.LoginProfile;
                var previousWeb=ledger.WebAccount(provider);
                answer=await Work(()=>Dispatch(method,a));
                if(method=="unbind" || !a.TryGetProperty("group",out var group) || group.ValueKind==JsonValueKind.Null)
                {
                    ClearLoginProfile(provider);
                    if(profile!=null && ledger.Remote(provider)?.LoginProfile!=profile)_=QueueProfileCleanup(profile,login:true);
                }
                if(previousWeb!=null && ledger.WebAccount(previousWeb.Provider)!=previousWeb)_=QueueProfileCleanup(previousWeb.Id,"已解除授权，旧档案清理待重试");
                break;
            case "bind":
                Rules.Require(!loggingIn,"请先完成或取消登录");
                loggingIn=true;
                try
                {
                    await Task.Yield();
                    var kind=a.GetProperty("kind").GetString()!;
                    Rules.Require(kind is "New API" or "sub2api 账户" or "DeepSeek","请选择账户访问令牌");
                    var proposal=ledger.PrepareBinding(a.GetProperty("provider").GetString()!,kind,
                        a.GetProperty("host").GetString()!,a.GetProperty("user").GetString());
                    var binding=proposal.Binding;
                    var value=ReadSecret($"{kind}  ·  {binding.Address}",kind,false,proposal.Previous!="");
                    answer=value==null?Cancelled:await VerifyCandidate(proposal,value,ending.Token);
                }
                catch(Exception ex){answer=LoginFailure(ex);}
                finally{loggingIn=false;}
                break;
            default: throw new InvalidDataException("未知操作");
        }
        return answer;
    }
}
