#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    async Task WebFactorScenarios(Binding profile)
    {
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
            lookupLoads!=4 || rateLoads!=5 || lists!=2 || details!=3 || unexpected!=0)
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
        if(extended)
        {
            var priorRates=rateLoads;var priorAvailable=availableLoads;
            rateLimited=!Option("--serial-groups");
            await WebPricesFor(profile,ending.Token,22);
            var expected=Option("--serial-groups")?1:2;
            if(rateLimited || rateLoads-priorRates!=expected || availableLoads-priorAvailable!=expected)
                throw new Exception("rate-limit retry");
            await CheckControllers(profile);
        }
        ledger.SetWebAccount("demo",profile,null);
        await ForgetProfile(profile.Id);
        ledger.SetGroupKey(ledger.Version(ledger.Get("Claude Code").Version!).GroupId,null);
    }
}
#endif
