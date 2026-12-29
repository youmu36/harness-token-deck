#if DEBUG
namespace Deck;

internal partial class Shell
{
    static volatile bool failBalance,denyBalance,verifyBalance;
    async Task WaitForUi(string test)
    {
        for(int n=0;n<110;n++)
        {
            if(await web.ExecuteScriptAsync("!!("+test+")")=="true")return;
            await Task.Delay(70);
        }
        await Check(test);
    }
    async Task FillUi(string selector,string value,string action="input")
    {
        var element=JsonSerializer.Serialize(selector);
        var text=JsonSerializer.Serialize(value);
        await WaitForUi("document.querySelector("+element+")");
        await web.ExecuteScriptAsync($"(()=>{{const el=document.querySelector({element});el.value={text};el.dispatchEvent(new Event('{action}',{{bubbles:true}}));}})()");
        await Task.Delay(80);
    }
    async Task PreviewFixtureLogin(string host)
    {
        await FillUi("dialog input[type=url]",host);
        await Click("继续登录");
        await WaitForUi("document.querySelector('dialog .verified')");
        await Check("!document.querySelector('dialog input[type=url]') && !document.body.innerText.includes('test@example.invalid')");
        if(host=="https://new.invalid")await Check("document.querySelector('dialog .verified').innerText.includes('用户 ID *2')");
    }
    async Task ConfirmFixtureLogin()
    {
        await Click("预览记账");
        await Click("确认启用远程钱包");
        await WaitForUi("!document.querySelector('dialog')");
    }

    async Task CheckReceiptWindows(string provider)
    {
        string id;
        lock(authorizationGate)id=grants.Single().Key;
        foreach(var narrow in new[]{false,true})
        {
            narrowReceipts=narrow;
            var args=JsonSerializer.SerializeToElement(new {provider,candidateId=id,history=true,paidUnit="CNY"});
            var data=await OpenReceipts(args);
            if(receiptWindows!=0 || collectingReceipts || data is not {Complete:true,Credit:12.345678m,Count:1} || data.Paid["CNY"]!=68)
                throw new Exception($"web receipt window, narrow={narrow}, review={data?.Issue}");
            ledger.DiscardReceipts(data.Id);
        }
        narrowReceipts=false;
        changeReceiptOwner=true;
        try
        {
            var args=JsonSerializer.SerializeToElement(new {provider,candidateId=id,history=true,paidUnit="CNY"});
            var rejected=await OpenReceipts(args);
            var log=Path.Combine(home,"receipt-failure.txt");
            if(rejected!=null || !File.Exists(log) || !File.ReadAllText(log).Contains("网页账户与钱包不符"))
                throw new Exception("account change during receipt collection was not detected");
            File.Delete(log);
        }
        finally{changeReceiptOwner=false;}
        await CheckMoreReceiptWindows(provider,id);
    }

    async Task WalletWizardScenarios()
    {
        await Click("供应商与钱包");
        await Click("创建供应商");
        await FillUi("dialog form input","向导样例");
        await Click("创建并开账");
        await Click("远程账户");
        await Check("!document.querySelector('input[type=url]') && !document.querySelector('dialog')");
        await Capture("wallet-connection");
        await Click("绑定远程账户");
        await Capture("wallet-login");
        await PreviewFixtureLogin("https://new.invalid");
        var provider=ledger.Wallets().Accounts.Single(a=>a.Provider.Name=="向导样例").Provider.Id;
        if(ledger.Remote(provider)!=null || !Directory.EnumerateFiles(home,"*.protected.pending").Any())throw new Exception("early authorization");
        await web.ExecuteScriptAsync("document.querySelector('dialog [aria-label=关闭]').click()");
        await Task.Delay(240);
        if(ledger.Remote(provider)!=null || Directory.EnumerateFiles(home,"*.protected.pending").Any())throw new Exception("cancelled grant leaked");
        await Click("查看钱包");
        await Click("绑定远程账户");
        await PreviewFixtureLogin("https://new.invalid");
        await CheckReceiptWindows(provider);
        await Click("从网页收集历史充值");
        await FillUi("body>dialog [aria-label=默认实付币种]","CNY","change");
        await Click("打开只读窗口");
        await Task.Delay(900);
        await WaitForUi("document.body.innerText.includes('采用历史充值')");
        await Check("document.body.innerText.includes('12.3456')&&document.body.innerText.includes('68')");
        await FillUi("[aria-label=调整默认实付币种]","USD","change");
        await WaitForUi("document.querySelector('body>dialog')?.innerText.includes('$68')");
        await web.ExecuteScriptAsync("document.querySelector('body>dialog .movement button').click()");
        await FillUi("[aria-label=本笔实付币种]","CNY","change");
        await Click("更新预览");
        await WaitForUi("!document.querySelector('[aria-label=本笔实付币种]') && document.querySelector('body>dialog')?.innerText.includes('¥68')");
        await Capture("receipt-preview");
        await Click("采用历史充值");
        await Check("document.querySelector('[aria-label=历史充值]').value==='auto'");
        await FillUi("dialog [aria-label=历史充值]","manual","change");
        await FillUi("dialog input[inputmode=decimal]","21.50");
        await FillUi("dialog [aria-label=历史充值]","auto","change");
        await Check("document.querySelector('dialog [aria-label=历史充值]').selectedOptions[0].textContent.includes('12.3456')");
        await Click("跳过两项");
        await FillUi("dialog [aria-label=历史消费]","manual","change");
        await FillUi("dialog input[inputmode=decimal]","0.000001");
        await Capture("wallet-alignment");
        await Click("预览记账");
        await Check("document.querySelector('dialog').innerText.includes('$0') && !document.querySelector('dialog').innerText.includes('0.000001')");
        await Capture("wallet-preview");
        await Click("上一步");
        await Check("document.querySelector('dialog input').value==='0.000001'");
        await ConfirmFixtureLogin();
        var binding=ledger.Remote(provider)!;
        if(binding==null || binding.Last?.Balance!=10 || ledger.Snapshot(provider).Wallet.PastSpent!=.000001m ||
            Directory.EnumerateFiles(home,"*.protected.pending").Any())throw new Exception("confirmation did not atomically activate login");
        await Check("!document.body.innerText.includes('校准余额') && !document.body.innerText.includes('登记到账')");
        await Click("设置充值比例");
        await Check("document.querySelector('[aria-label=每单位实付]').value==='1'");
        await FillUi("dialog [aria-label=每单位实付]","6.812345");
        await FillUi("dialog [aria-label=实付币种]","CNY","change");
        await Click("保存比例");
        await WaitForUi("!document.querySelector('dialog') && document.body.innerText.includes('6.8123')");
        if(ledger.Snapshot(provider) is not {PaymentRate:6.812345m,PaymentCurrency:"CNY"})throw new Exception("payment rate precision");
        await Click("补记历史充值");
        await FillUi("dialog input[inputmode=decimal]","12.345678");
        await Click("预览补记");
        await Click("确认补记");
        await WaitForUi("document.body.innerText.includes('12.3456')");
        await Capture("wallet-remote");
        failBalance=true;
        await balances.Refresh(provider);
        await Task.Delay(150);
        await Check("!document.querySelector('.balance-warning')");
        await balances.Refresh(provider);
        await WaitForUi("document.querySelector('.balance-warning')?.innerText.includes('502')");
        await web.ExecuteScriptAsync("document.querySelector('main').scrollTo(0,99999)");
        await Task.Delay(120);
        await Check("document.querySelector('.balance-warning').getBoundingClientRect().top>=0");
        await Capture("wallet-warning");
        await web.ExecuteScriptAsync("document.querySelector('[aria-label=关闭同步提醒]').click()");
        await balances.Refresh(provider);
        await Task.Delay(200);
        await Check("!document.querySelector('.balance-warning')");
        failBalance=false;
        await balances.Refresh(provider);
        failBalance=true;
        await balances.Refresh(provider);
        await balances.Refresh(provider);
        await WaitForUi("document.querySelector('.balance-warning')?.innerText.includes('502')");
        failBalance=false;
        await Click("立即重试");
        await WaitForUi("!document.querySelector('.balance-warning')");
        var period=ledger.Snapshot(provider).PeriodId;
        verifyBalance=true;
        await balances.Refresh(provider);
        await balances.Refresh(provider);
        await WaitForUi("document.querySelector('.balance-warning')?.innerText.includes('网页验证')");
        if(ledger.Remote(provider) is not {NeedsLogin:false} || !File.Exists(KeyPath(binding.Id)))
            throw new Exception("site challenge removed a valid binding");
        verifyBalance=false;
        await Click("立即重试");
        await WaitForUi("!document.querySelector('.balance-warning')");
        denyBalance=true;
        await balances.Refresh(provider);
        await WaitForUi("document.querySelector('.balance-warning')?.innerText.includes('拒绝')");
        await Task.Delay(350);
        await Check("document.querySelector('.balance-warning').innerText.includes('向导样例')");
        if(ledger.Remote(provider)!=null || File.Exists(KeyPath(binding.Id)))throw new Exception("expired authorization retained");
        denyBalance=false;
        await Click("重新登录");
        await WaitForUi("document.querySelector('dialog input[type=url]')?.value==='https://new.invalid'");
        await Click("继续登录");
        await WaitForUi("document.querySelector('dialog')?.innerText.includes('确认重新登录')");
        await Click("确认重新登录");
        await WaitForUi("!document.querySelector('.balance-warning')&&!document.querySelector('dialog')");
        binding=ledger.Remote(provider)!;
        if(binding==null || ledger.Snapshot(provider).PeriodId!=period || ledger.Snapshot(provider).PaymentRate!=6.812345m)
            throw new Exception("same account lost period or payment setting after re-login");
        await Click("切回本地");
        await Click("预览切换");
        await Click("确认切回本地");
        await WaitForUi("document.body.innerText.includes('校准余额')");
        if(ledger.Remote(provider)!=null || File.Exists(KeyPath(binding.Id)) || ledger.WalletOf(provider).Balance!=10)
            throw new Exception("downgrade lost balance or kept credential");
        await web.ExecuteScriptAsync("const picker=document.querySelector('[aria-label=账本期间]');picker.selectedIndex=1;picker.dispatchEvent(new Event('change'))");
        await Task.Delay(280);
        await Check("document.body.innerText.includes('封存期间') && document.querySelector('.movement').innerText.includes('初始基线')");
        await Check("!document.body.innerText.includes('登记到账') && !document.body.innerText.includes('校准余额')");
        await Capture("wallet-frozen");
        await Click("返回当前期间");
        await LocalFundingScenarios(provider);
        File.WriteAllText(Path.Combine(home,"smoke.txt"),"OK: staged login, cookie and site-client profiles, account switch rejection, history precision, payment rate, supplement, balance retries, same-period re-login, downgrade, archived view, mixed funding and optional binding");
    }
}
#endif
