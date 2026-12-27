#if DEBUG
namespace Deck;

internal partial class Shell
{
    async Task LocalFundingScenarios(string provider)
    {
        await Click("登记到账");
        await Check("!document.querySelector('[aria-label=赠送部分]')");
        await Click("充值与赠送");
        await FillUi("dialog [aria-label=充值部分]","2.000001");
        await FillUi("dialog [aria-label=赠送部分]","1");
        await FillUi("dialog [aria-label=实际支付]","12");
        await FillUi("dialog [aria-label=支付币种]","CNY","change");
        await Capture("wallet-funding");
        await Click("保存到账");
        await WaitForUi("!document.querySelector('dialog') && document.body.innerText.includes('$13') && !document.body.innerText.includes('13.000001')");
        if(ledger.Wallets(selected:provider).Accounts.Single().Paid["CNY"]!=12)
            throw new Exception("mixed deposit lost payment");
        await Click("更正与校准");
        await Check("document.querySelector('dialog [aria-label=赠送部分]').value==='1'");
        await Click("赠送");
        await Check("!document.querySelector('dialog [aria-label=实际支付]')");
        await Click("保存到账");
        await Confirm("移除这笔实际支付");
        await WaitForUi("!document.querySelector('dialog') && document.querySelector('.movement')?.innerText.includes('赠送')");
        var result=ledger.Wallets(selected:provider).Accounts.Single();
        if(result.Wallet is not {Balance:13.000001m,Credit:0,Gift:3.000001m} || result.Paid.Count!=0)
            throw new Exception("mixed deposit reclassification");
        var group=ledger.Publish(provider,"钱包分组",1,[]).GroupId;
        ledger.SetGroupKey(group,new("synthetic-wallet","••••"));
        await Click("绑定远程账户");
        await FillUi("[aria-label=站点类型]","sub2api","change");
        await Check("!document.querySelector('dialog [aria-label=余额查询授权]') && !document.querySelector('dialog').innerText.includes('API Key')");
        await Check("document.querySelector('dialog').innerText.includes('访问令牌') && document.querySelector('dialog').innerText.includes('网页登录')");
        await Click("取消");
        await Click("← 返回总览");
        await Click("创建供应商");
        await FillUi("dialog form input","新建并绑定");
        await web.ExecuteScriptAsync("document.querySelector('dialog input[type=checkbox]').click()");
        await Capture("create-and-bind");
        await Click("开账并继续绑定");
        await WaitForUi("document.querySelector('dialog [aria-label=站点类型]')");
        await Click("取消");
        await Check("document.querySelector('.wallet-summary').innerText.includes('本地估算')");
    }
}
#endif
