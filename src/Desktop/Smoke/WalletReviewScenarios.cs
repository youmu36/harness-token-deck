#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    async Task WalletReviewScenarios()
    {
        await Click("← 返回总览");
        await web.ExecuteScriptAsync("[...document.querySelectorAll('.account')].find(b=>b.textContent.includes('倍率演示')).click()");
        await Task.Delay(190);
        await Click("同步倍率");
        await Click("加载密钥别名");
        await Check("document.querySelectorAll('.pick-list .choice').length===36 && !document.querySelector('dialog select')");
        await web.ExecuteScriptAsync("const pick=document.querySelector('.pick-list');pick.scrollTop=pick.scrollHeight;pick.lastElementChild.dispatchEvent(new MouseEvent('mouseover',{bubbles:true}));pick.lastElementChild.click()");
        await Task.Delay(200);
        await Check("document.querySelector('.choice:last-child input').checked && document.querySelector('.pick-list').scrollTop>0");
        await Capture("aliases");
        await Check("!document.querySelector('dialog').innerText.includes('账户分组')");
        await Click("保存并同步");
        await Task.Delay(260);
        await Check("document.querySelector('.group-list').innerText.includes('已同步') && !document.querySelector('dialog')");
        await Click("查看钱包");
        await Check("document.querySelector('.ledger-scroll').scrollHeight>document.querySelector('.ledger-scroll').clientHeight");
        await Click("复核小额充值");
        await Check("document.querySelector('dialog').innerText.includes('$0.0307') && !document.querySelector('dialog').innerText.includes('0.03072') && document.querySelector('dialog button.primary').disabled");
        await web.ExecuteScriptAsync("document.querySelector('dialog input').click()");
        await Task.Delay(160);
        await Capture("review");
        await web.ExecuteScriptAsync("document.querySelector('dialog button.primary').click()");
        await Task.Delay(350);
        await Confirm();
        await Check("!document.querySelector('dialog') && !document.querySelector('.review') && document.querySelectorAll('.movement').length===24");
        await Capture("scroll");
        if(extended)
        {
            await web.ExecuteScriptAsync("document.querySelector('[aria-label=上一个有记录的日期]').click()");
            await Task.Delay(220);
            for(int batch=1;batch<=20;batch++)
            {
                if(batch>1)await Click("加载当天更多流水");
                var expected=(2100-100*batch).ToString("0000");
                await Check($"document.body.innerText.includes('当天第 {batch} 批') && document.querySelectorAll('.ledger-scroll .movement').length===24 && document.querySelector('.movement').innerText.includes('模拟流水-{expected}')");
            }
            await web.ExecuteScriptAsync("const flow=document.querySelector('.ledger-scroll');flow.scrollTop=flow.scrollHeight");
            await Task.Delay(200);
            await Check("flow.scrollTop>0 && flow.querySelectorAll('.movement').length===24 && flow.innerText.includes('模拟流水-0001')");
            await Click("加载当天更多流水");
            await Check("flow.querySelectorAll('.movement').length===1 && flow.innerText.includes('模拟流水-0000')");
            await web.ExecuteScriptAsync("document.querySelector('[aria-label=下一个有记录的日期]').click()");
            await Task.Delay(200);
            await Check("flow.scrollTop===0 && !flow.innerText.includes('模拟流水') && !document.body.innerText.includes('上一批')");
            File.AppendAllText(Path.Combine(home,"resources.txt"),"2001 movements, 20 full batches + tail, max 24 DOM rows, date reset\n");
        }
        await Click("配置供应商");
        await Click("← 返回总览");
    }
}
#endif
