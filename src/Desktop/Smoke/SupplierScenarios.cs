#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    async Task SupplierScenarios()
    {
        await web.ExecuteScriptAsync("document.querySelector('.account').click()");
        await Task.Delay(200);
        await Check("!!document.querySelector('.group-list') && !document.querySelector('form')");
        await Capture("groups");
        await Click("管理供应商");
        await Check("document.querySelectorAll('dialog form input').length===1 && !document.querySelector('dialog input[type=url]')");
        await Click("保存资料");
        await web.ExecuteScriptAsync("[...document.querySelectorAll('button')].find(b=>b.textContent.trim()==='创建分组').click()");
        await Task.Delay(130);
        await Check("!!document.querySelector('dialog form')");
        await Click("从模型池导入");
        await Check("document.querySelectorAll('.choices label').length>=2");
        await Click("全选当前结果");
        await web.ExecuteScriptAsync("document.querySelector('body>dialog .primary').click()");
        await Task.Delay(180);
        await Check("document.querySelectorAll('dialog tbody tr').length>=2");
        await Click("改价");
        await web.ExecuteScriptAsync("document.querySelector('body>dialog details').open=true");
        await Click("添加整笔阶梯");
        await Check("document.querySelectorAll('body>dialog input[required]').length>=5");
        await web.ExecuteScriptAsync("document.querySelector('body>dialog button[aria-label=关闭]').click()");
        await Task.Delay(150);
        await web.ExecuteScriptAsync("""
            const groupName=document.querySelector('dialog form input');
            groupName.value='并行测试'; groupName.dispatchEvent(new Event('input'));
            """);
        await Capture("group-editor");
        ledger.SetGroupKey(ledger.Version(ledger.Get("Claude Code").Version!).GroupId,new("synthetic","••••"));
        await Click("保存价格组");
        await Check("!document.querySelector('dialog') && document.querySelector('.group-list').innerText.includes('并行测试')");
        await Click("同步倍率");
        await Check("document.querySelector('dialog').innerText.includes('前往远程账户') && !document.body.innerText.includes('公开分组')");
        await Capture("sync");
        await Click("前往远程账户");
        await Check("!document.querySelector('[aria-label=站点类型]') && !document.querySelector('.group-list')");
        await Click("← 返回总览");
        await Click("创建供应商");
        await FillUi("dialog form input","授权测试");
        await Click("创建并开账");
        await Click("远程账户");
        await Click("绑定远程账户");
        await Check("document.querySelector('[aria-label=站点类型]').options.length===3 && document.querySelectorAll('dialog .subnav button').length===2");
        await Click("访问令牌");
        await FillUi("dialog [aria-label='用户 ID']","22");
        await PreviewFixtureLogin("https://new.invalid");
        await ConfirmFixtureLogin();
        var provider=ledger.Wallets().Accounts.Single(a=>a.Provider.Name=="授权测试").Provider.Id;
        await Check("document.body.innerText.includes('移除本机授权') && !document.body.innerText.includes('test@example.invalid')");
        var newAccount=ledger.Remote(provider) ?? throw new Exception("New API bridge did not bind");
        if(newAccount.User!="22" || Unlock(newAccount.Id)!="fixture-token")
            throw new Exception("New API protected login not available");
        await Click("移除本机授权");
        await Confirm("移除本机授权");
        await WaitForUi("document.body.innerText.includes('本机尚未授权')");
        if(ledger.Remote(provider)!=null || File.Exists(KeyPath(newAccount.Id)))throw new Exception("New API credential not cleared");
        await Click("重新登录");
        await PreviewFixtureLogin("https://new-web.invalid");
        await ConfirmFixtureLogin();
        var webAccount=ledger.Remote(provider)??throw new Exception("New API challenge did not bind in WebView2");
        if(webAccount.User!="22" || loginWindow!=null || Unlock(webAccount.Id).Contains("password"))
            throw new Exception("New API web authorization lifetime");
        var savedWeb=Unlock(webAccount.Id);
        if(!savedWeb.Contains("browser-session") || !savedWeb.Contains("browser-refresh"))
            throw new Exception("New API web refresh grant was not saved");
        await Check("!document.querySelector('main .panel [role=status]') && !document.body.innerText.includes('正在建立余额基线')");
        await Click("移除本机授权");
        await Confirm("移除本机授权");
        await WaitForUi("document.body.innerText.includes('本机尚未授权')");
        if(File.Exists(KeyPath(webAccount.Id)))throw new Exception("New API web credential not cleared");
        if(extended)
        {
            cancelCheck=true;retryEnabled=false;
            var cancelled=await StartLogin(provider,"https://sub.invalid","sub2api 账户",0);
            cancelCheck=false;
            if(cancelled.Status!="cancelled" || !retryEnabled || ledger.Remote(provider)!=null)
                throw new Exception("cancelled web verification changed account");
        }
        await Click("重新登录");
        await FillUi("[aria-label=站点类型]","sub2api","change");
        await Check("document.querySelectorAll('dialog .subnav button').length===2 && !document.querySelector('[aria-label=余额查询授权],.web-rates')");
        await Capture("sub-login");
        await PreviewFixtureLogin("https://sub.invalid/keys");
        await ConfirmFixtureLogin();
        if(earlyEnabled)throw new Exception("web login enabled before verification");
        await CheckSavedSub(provider,true);
        await Click("更换绑定");
        await Click("访问令牌");
        await PreviewFixtureLogin("https://sub.invalid");
        await WaitForUi("document.querySelector('dialog')?.innerText.includes('确认重新登录')");
        await Click("确认重新登录");
        await WaitForUi("!document.querySelector('dialog')");
        await CheckSavedSub(provider,false);
        await Click("← 返回总览");
        // Exercise retained, standalone profiles from earlier releases without offering new ones.
        var profile=new Binding(Guid.NewGuid().ToString("N"),"demo",Ledger.WebKind,"https://keys.invalid","81","USD");
        ledger.SetWebAccount("demo",null,profile);
        await web.ExecuteScriptAsync("document.querySelector('.account').click()");
        await Task.Delay(250);
        await WebFactorScenarios(profile);
        await WalletReviewScenarios();
    }

    async Task CheckSavedSub(string provider,bool browser)
    {
        var account=ledger.Remote(provider)??throw new Exception("missing sub2api grant");
        if(account.Kind!="sub2api 账户" || ledger.WebAccount(provider)!=null ||
           Unlock(account.Id).Contains("renew-sub")!=browser || Unlock(account.Id).Contains("temporary"))
            throw new Exception("unexpected sub2api grant");
        using var http=new System.Net.Http.HttpClient(new FixtureHandler());
        var restarted=new RemoteClient(http,Unlock,ledger.CredentialFile,SaveGrant);
        var reading=await restarted.Query(account,default);
        var rates=await restarted.Groups(account,default);
        var keys=await restarted.Tokens(account,rates,default);
        var deposits=await restarted.Deposits(account,reading,0,default);
        if(reading is not {AccountId:81,Balance:17.5m} || rates.Single().Factor!=.35m || keys.Single().Id!=22 || deposits.Account!="81")
            throw new Exception("account grant must cover balance, rates and deposits after restart");
    }
}
#endif
