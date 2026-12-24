#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    async Task WebFactorScenarios()
    {
        web.WebMessageReceived+=CountRequests;fullReads=0;
        await web.ExecuteScriptAsync("""
            const clickedWeb=performance.now();
            document.querySelector('.web-rates button').click();
            requestAnimationFrame(()=>{const button=document.querySelector('.web-rates button');
                if(button?.disabled&&button.innerText.includes('正在'))window.loginFeedback=performance.now()-clickedWeb});
            """);
        await Task.Delay(190);
        await Check("typeof window.loginFeedback==='number'");
        File.AppendAllText(Path.Combine(home,"resources.txt"),"login feedback at frame "+await web.ExecuteScriptAsync("loginFeedback.toFixed(1)")+" ms\n");
        await Check("document.querySelector('.web-rates button').disabled && document.querySelector('.web-rates button').innerText.includes('正在') && [...document.querySelectorAll('form button')].some(b=>b.innerText==='邮箱登录')");
        if((await StartLogin("demo","https://keys.invalid","webLogin",0)).Status!="busy")throw new Exception("duplicate sign-in accepted");
        for(int wait=0;wait<100 && ledger.WebAccount("demo")==null;wait++)await Task.Delay(100);
        await Task.Delay(260);
        await Check("document.body.innerText.includes('重新登录网页') && !document.querySelector('.alert')");
        web.WebMessageReceived-=CountRequests;
        if(fullReads!=0)throw new Exception("login reloaded unrelated wallets or catalog");
        var profile=ledger.WebAccount("demo")!;
        if(earlyEnabled || owners!=1 || loginLoads!=1 || lists!=0 || details!=0 || unexpected!=0 || rateLoads!=2)throw new Exception("login requested key list or failed to renew");
        await Click("价格组");
        await Click("同步倍率");
        await Click("加载密钥别名");
        for(int wait=0;wait<60 && await web.ExecuteScriptAsync("!!document.querySelector('.pick-list .choice')")!="true";wait++)await Task.Delay(100);
        await Check("['网页别名','abcd…1234','0.35×'].every(s=>document.querySelector('.pick-list')?.innerText.includes(s)) && !document.body.innerText.includes('abcd0000001234')");
        await web.ExecuteScriptAsync("document.querySelector('.pick-list .choice').click()");
        await Task.Delay(150);
        await Capture("web-rates");
        await Click("仅保存设置");
        for(int wait=0;wait<60 && !ledger.Links().Any(l=>l.Binding==profile.Id);wait++)await Task.Delay(100);
        if(ledger.Links().Single(l=>l.Binding==profile.Id) is not {TokenId:22,VerifiedFactor:.35m,Enabled:false})
            throw new Exception("web link");
        var rate=await Task.Run(()=>ReadRatio(profile,new("demo","常用价格组",profile.Id,"演示组",true,TokenId:22,TokenMask:"abcd…1234"),ending.Token));
        if(rate.Factor!=.35m || lists!=2 || noise!=1 || details!=2 || unexpected!=0 || lookupLoads!=3)
            throw new Exception($"website sync: list {lists}, sidebar {noise}, detail {details}, lookup {lookupLoads}");
        var shared=await Task.WhenAll(new long[]{22,22,23}.Select(id=>WebPricesFor(profile,ending.Token,id)));
        if(!ReferenceEquals(shared[0],shared[1]) || shared[2].Tokens.Single().Id!=23 ||
            lookupLoads!=4 || rateLoads!=6 || lists!=2 || details!=3 || unexpected!=0)
            throw new Exception("web batch didn't share rates and isolate each key");
        await Task.Delay(100);
        if(webReads.Count!=0)throw new Exception("web batch retained after completion");
        await Click("同步倍率");
        await Click("立即同步已关联倍率");
        for(int wait=0;wait<60 && ledger.Links().Single(l=>l.Binding==profile.Id).Status!="已同步";wait++)await Task.Delay(100);
        await Task.Delay(200);
        await Check("document.querySelector('.binding').innerText.includes('已同步') && !document.querySelector('.pick-list')");
        if(lists!=2 || details!=4 || unexpected!=0 || lookupLoads!=5 ||
            ledger.Version(ledger.Get("Claude Code").Version!).Factor!=.35m)
            throw new Exception("manual sync must apply the override without a list read");
        await web.ExecuteScriptAsync("document.querySelector('dialog [aria-label=关闭]').click()");
        await Task.Delay(140);
        denyGroup=true;retryEnabled=false;
        var denied=await StartLogin("demo",profile.Address,"webLogin",0);
        denyGroup=false;
        if(denied.Status!="denied" || !denied.Message.Contains("权限") || !retryEnabled || ledger.WebAccount("demo")!=profile)
            throw new Exception("group denial should preserve original binding and allow retry");
        if(extended)
        {
            foreach(bool reload in new[]{false,true})
            {
                cancelCheck=!reload;reloadCheck=reload;retryEnabled=false;
                var interrupted=await StartLogin("demo",profile.Address,"webLogin",0);
                cancelCheck=reloadCheck=false;
                if(interrupted.Status!="cancelled" || !retryEnabled || ledger.WebAccount("demo")!=profile)
                    throw new Exception("aborting or reloading an in-flight login must restore retry and discard the result");
            }
            var priorRates=rateLoads;var priorAvailable=availableLoads;var priorOwners=owners;
            rateLimited=!Option("--serial-groups");
            var expected=rateLimited?2:1;
            switchUser=true;retryEnabled=false;
            var declined=await StartLogin("demo",profile.Address,"webLogin",0);
            switchUser=false;
            if(declined.Status!="cancelled" || !retryEnabled || !switchAsked || ledger.WebAccount("demo")!=profile)
                throw new Exception("declining account switch must restore retry and preserve authorization");
            if(rateLimited || rateLoads-priorRates!=expected || availableLoads-priorAvailable!=expected || owners!=priorOwners+1)
                throw new Exception("expected one fallback on a 429, no duplicate account check");
            File.AppendAllText(Path.Combine(home,"resources.txt"),"offline login, rate-limit fallback and declined replacement OK\n");
            await CheckControllers(profile);
        }
        ledger.SetWebAccount("demo",profile,null);
        await ForgetProfile(profile.Id);
        ledger.SetGroupKey(ledger.Version(ledger.Get("Claude Code").Version!).GroupId,null);
    }
}
#endif
