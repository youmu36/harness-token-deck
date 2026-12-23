#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    async Task CheckRemoteConsumption()
    {
        await Check("""
            [...document.querySelectorAll('.movement')].filter(el=>el.innerText.includes('疑似其他设备消费')).length===1 &&
            [...document.querySelectorAll('.movement')].some(el=>el.innerText.includes('远程消费 $0.75') && el.innerText.includes('疑似其他设备消费'))
            """);
        await web.ExecuteScriptAsync("document.querySelector('.ledger-scroll').scrollIntoView({block:'center'})");
        await Task.Delay(120);
        await Capture("remote-wallet");
    }

    async Task CheckDeviceDiary()
    {
        await Check("document.querySelector('tbody').innerText.includes('疑似其他设备消费 $0.75')");
        await web.ExecuteScriptAsync("document.querySelector('tbody').scrollIntoView({block:'center'})");
        await Task.Delay(120);
    }

    async Task WalletScenarios()
    {
        await Check("document.body.innerText.includes('9,007,199,254,740,993.3123') && document.body.innerText.includes('¥68.001')");
        await web.ExecuteScriptAsync("[...document.querySelectorAll('.account')].find(x=>x.textContent.includes('精度校验')).click()");
        await Task.Delay(200);
        await Check("!document.querySelector('form') && document.body.innerText.includes('资金流水')");
        await Check("document.querySelectorAll('.pending-money').length===2 && document.querySelector('.wallet-summary').innerText.includes('待处理')");
        await Capture("wallet");
        await web.ExecuteScriptAsync("document.querySelector('[aria-label=选择流水日期]').click()");
        await Task.Delay(120);
        await Check("document.querySelectorAll('.dates button:disabled').length>=27 && document.querySelectorAll('.dates button:not(:disabled)').length===1");
        await Check("document.querySelector('.calendar .popup').getBoundingClientRect().bottom<=innerHeight && document.querySelector('.calendar .popup').getBoundingClientRect().top>=0");
        await Capture("statement-calendar");
        await web.ExecuteScriptAsync("document.querySelector('.dates button:not(:disabled)').click()");
        await Task.Delay(100);
        await Check("new Set([...document.querySelectorAll('.wallet-summary .metrics>div')].map(n=>n.offsetTop)).size===2 && !!document.querySelector('[aria-label=调整历史消费]')");
        await web.ExecuteScriptAsync("document.querySelector('[aria-label=调整历史充值]').click()");
        await Task.Delay(140);
        await Check("document.querySelector('dialog select').value==='历史充值'");
        await web.ExecuteScriptAsync("document.querySelector('dialog [aria-label=关闭]').click();document.querySelector('.flow-settings input').click()");
        await Task.Delay(160);
        await Check("!document.querySelector('.subnav').innerText.includes('本地资金流水')");
        await web.ExecuteScriptAsync("document.querySelector('.flow-settings input').click()");
        await Task.Delay(140);
        await Click("本地资金流水");
        await Click("更正与校准");
        await Check("['0.1','0.2','68.001'].every((n,i)=>document.querySelectorAll('form input')[i].value===n)");
        await web.ExecuteScriptAsync("document.querySelector('dialog button[aria-label=关闭]').click()");
        await Task.Delay(100);
        await Click("校准余额");
        await web.ExecuteScriptAsync("""

            const field=document.querySelector('[placeholder="目标余额"]');
            field.value='9007199254740993.3123456790';field.dispatchEvent(new Event('input'));
            [...document.querySelectorAll('button')].find(x=>x.textContent.trim()==='校准本地余额').click()
            """);
        await Task.Delay(400);
        await Confirm("调整 0.0000000001");
        if (ledger.Wallets().Accounts.Single(x=>x.Provider.Id=="exact").Wallet.Balance!=9007199254740993.3123456790m)
            throw new Exception("decimal round-trip");
        await Click("更正账目");
        await Check("document.querySelector('dialog input[type=checkbox]').checked");
        await web.ExecuteScriptAsync("""
            const costField=document.querySelector('dialog input[inputmode=decimal]');
            costField.value='10';costField.dispatchEvent(new Event('input'));
            document.querySelector('dialog button.primary').click()
            """);
        await Task.Delay(420);await Confirm("确认更正");
        await Check("document.body.innerText.includes('消费总额更正') && !document.querySelector('dialog')");
        await web.ExecuteScriptAsync("document.querySelector('main button.link').click()");
        await Task.Delay(180);
        await web.ExecuteScriptAsync("[...document.querySelectorAll('.account')].find(b=>b.textContent.includes('示例账户')).click()");
        await Task.Delay(220);
        await Click("更正与校准");
        await Check("document.querySelector('dialog select').value==='充值' && document.querySelector('dialog [aria-label=到账金额]').value==='55'");
        await Capture("correct-deposit");
        await web.ExecuteScriptAsync("""
            const type=document.querySelector('dialog select');
            type.value='赠送';type.dispatchEvent(new Event('change'));
            const amt=document.querySelector('dialog [aria-label=到账金额]');amt.value='55.25';amt.dispatchEvent(new Event('input'));
            document.querySelector('dialog button.primary').click()
            """);
        await Task.Delay(300);
        await Confirm("55.25");
        await Check("document.body.innerText.includes('远程赠送') && document.body.innerText.includes('$55.25') && !document.querySelector('dialog')");
        await Click("日记账本");
        await Check("!!document.querySelector('table') && document.body.innerText.includes('$55')");
        await Check("document.querySelector('thead').innerText.includes('原始估算') && !!document.querySelector('[aria-label=账本月份]')");
        await Click("远程账本");
        await Check("document.querySelector('thead').innerText.includes('待核对') && !document.querySelector('thead').innerText.includes('原始估算') && localStorage.getItem('diaryView')==='remote'");
        await CheckDeviceDiary();
        await Capture("diary-remote");
        await Click("本地资金流水");
        await Check("!document.querySelector('[aria-label=每页天数]')");
        await Click("日记账本");
        await Check("document.querySelector('thead').innerText.includes('待核对')");
        await Click("本地账本");
        await Capture("diary-local");
        foreach(var pane in new[]{"日记账本","本地消费校准","远程观测流水","本地资金流水"})
        {
            await Click(pane);
            await Check("getComputedStyle(document.querySelector('.ledger-scroll')).overflowY==='auto' && document.querySelector('.ledger-scroll').clientHeight<=innerHeight*0.6");
            if(pane=="远程观测流水")await CheckRemoteConsumption();
            if(pane=="本地消费校准")
            {
                await Click("调整充值与赠送");
                await Check("document.querySelector('dialog').innerText.includes('赠送')");
                await web.ExecuteScriptAsync("document.querySelector('dialog [aria-label=关闭]').click()");
                await Task.Delay(150);
                await Click("处理差额");
                await Check("document.querySelector('dialog input').value==='1'");
                await web.ExecuteScriptAsync("document.querySelector('dialog input[type=checkbox]').click()");
                await Task.Delay(150);
                await Capture("calibration");
                await Click("预览校准");await Confirm("应用校准");
                await Task.Delay(200);
                await Check("!document.querySelector('dialog') && document.body.innerText.includes('已校准')");
                await Click("处理差额");
                await Click("撤销校准");
                await Task.Delay(200);
                await Confirm("撤销校准");
                await Check("!document.querySelector('dialog') && !document.body.innerText.includes('已校准')");
            }
        }
        await web.ExecuteScriptAsync("document.querySelector('main button.link').click()");
        await Task.Delay(160);
    }
}
#endif
