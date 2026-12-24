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
        await Check("!!document.querySelector('[aria-label=站点类型]') && !document.querySelector('.group-list') && !document.querySelector('[aria-label=余额查询授权]')");
        await Check("document.body.innerText.includes('账号登录') && document.body.innerText.includes('用户 ID')");
        await web.ExecuteScriptAsync("""
            const newAddress=document.querySelector('main input[type=url]');
            newAddress.value='https://new.invalid';newAddress.dispatchEvent(new Event('input'));
            """);
        await Click("账号登录");
        for(int n=0;n<80 && (loggingIn || ledger.Remote("demo")==null);n++)await Task.Delay(50);
        await Check("document.body.innerText.includes('解除绑定') && !document.body.innerText.includes('test@example.invalid')");
        var newAccount=ledger.Remote("demo") ?? throw new Exception("New API bridge did not bind");
        var loginClient=new RemoteClient(remoteHttp,Unlock,ledger.CredentialFile);
        if(newAccount.User!="22" || loginClient.RememberedLogin(newAccount,newAccount.Address)?.Username!="test@example.invalid")
            throw new Exception("New API protected login not available");
        await Click("解除绑定");
        await Confirm("解除绑定");
        if(ledger.Remote("demo")!=null || File.Exists(KeyPath(newAccount.Id)))throw new Exception("New API credential not cleared");
        await web.ExecuteScriptAsync("""
            const challengeAddress=document.querySelector('main input[type=url]');
            challengeAddress.value='https://new-web.invalid';challengeAddress.dispatchEvent(new Event('input'));
            """);
        await Click("账号登录");
        for(int n=0;n<180 && (loggingIn || ledger.Remote("demo")==null);n++)await Task.Delay(50);
        var webAccount=ledger.Remote("demo")??throw new Exception("New API challenge did not bind in WebView2");
        if(webAccount.User!="22" || loginWindow!=null || loginClient.RememberedLogin(webAccount,webAccount.Address)!=null)
            throw new Exception("New API web authorization lifetime");
        var savedWeb=Unlock(webAccount.Id);
        if(!savedWeb.Contains("browser-session") || !savedWeb.Contains("browser-refresh"))
            throw new Exception("New API web refresh grant was not saved");
        await Check("!document.querySelector('main .panel [role=status]') && !document.body.innerText.includes('正在建立余额基线')");
        await Click("解除绑定");
        await Confirm("解除绑定");
        if(File.Exists(KeyPath(webAccount.Id)))throw new Exception("New API web credential not cleared");
        await web.ExecuteScriptAsync("const siteKind=document.querySelector('[aria-label=站点类型]');siteKind.value='sub2api';siteKind.dispatchEvent(new Event('change'))");
        await Task.Delay(100);
        await Check("document.querySelector('[aria-label=余额查询授权]')?.selectedIndex===0");
        await Capture("reuse");
        await web.ExecuteScriptAsync("siteKind.value='sub2api 账户';siteKind.dispatchEvent(new Event('change'))");
        await Task.Delay(100);
        await Check("document.body.innerText.includes('邮箱登录') && document.body.innerText.includes('网页登录同步倍率') && !document.querySelector('[aria-label=余额查询授权]')");
        await web.ExecuteScriptAsync("""
            const address=document.querySelector('main input[type=url]');
            address.value='https://keys.invalid/keys';address.dispatchEvent(new Event('input'));
            """);
        await Task.Delay(100);
        if(extended)
        {
            await Click("邮箱登录");
            await Check("document.body.innerText.includes('取消邮箱登录')");
            await Click("取消邮箱登录");
            await Check("document.body.innerText.includes('已取消登录') && !document.querySelector('.web-rates button').disabled");
            if(ledger.Remote("demo")!=null || emailRequest!=null)throw new Exception("cancelled email login");
            offline=true;
            await Click("邮箱登录");
            for(int n=0;n<20 && loggingIn;n++)await Task.Delay(50);
            await Task.Delay(150);
            await Check("document.body.innerText.includes('站点连接失败，请检查网络后重试') && !document.querySelector('.web-rates button').disabled");
            if(ledger.Remote("demo")!=null)throw new Exception("offline login wrote a binding");
            offline=false;
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            await Click("邮箱登录");
            await Check("document.body.innerText.includes('正在读取站点设置') && document.querySelector('.web-rates button').innerText==='网页登录同步倍率'");
            for(int n=0;n<145 && loggingIn;n++)await Task.Delay(100);
            await Task.Delay(150);
            await Check("document.body.innerText.includes('读取站点设置超时，请检查网络后重试') && !document.querySelector('.web-rates button').disabled");
            if(ledger.Remote("demo")!=null || elapsed.Elapsed.TotalSeconds<11)throw new Exception("settings timeout");
            File.AppendAllText(Path.Combine(home,"resources.txt"),$"settings timeout feedback {elapsed.ElapsedMilliseconds} ms, no new binding\n");
        }
        await WebFactorScenarios();
        await WalletReviewScenarios();
    }
}
#endif
