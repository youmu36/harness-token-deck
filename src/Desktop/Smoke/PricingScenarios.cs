#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    async Task PricingScenarios()
    {
        await Check("document.querySelectorAll('.category').length>=6 && !document.body.innerText.includes('数据校准')");
        await Check("getComputedStyle(document.querySelector('.examples small')).fontSize==='15px'");
        await Capture("model-pool");
        await Click("远程导入");
        await Check("!!document.querySelector('[aria-label=中转站网址]') && !document.querySelector('.prices')");
        await web.ExecuteScriptAsync("const url=document.querySelector('[aria-label=中转站网址]');url.value='https://html.invalid/pricing';url.dispatchEvent(new Event('input'))");
        await Click("预览原价");
        await Check("document.querySelector('dialog .alert').innerText.includes('兼容的模型价格数据')");
        await web.ExecuteScriptAsync("url.value='https://private.invalid';url.dispatchEvent(new Event('input'))");
        await Click("预览原价");
        await Check("document.querySelector('dialog .alert').innerText.includes('要求登录')");
        await web.ExecuteScriptAsync("url.value='https://catalog.invalid/pricing';url.dispatchEvent(new Event('input'))");
        await Task.Delay(140);
        await Check("document.querySelector('[aria-label=报价来源]').disabled && document.querySelector('dialog').innerText.includes('不发送账户凭据')");
        await Click("预览原价");
        await Check("document.querySelectorAll('.prices .company').length===3 && document.querySelectorAll('.prices tbody input:checked').length===0 && document.querySelector('.prices').innerText.includes('非按 Token')");
        await Check("document.querySelector('.prices .rule')?.innerText.includes('峰谷')");
        await Capture("price-preview");
        await web.ExecuteScriptAsync("document.querySelector('[aria-label=\"选择 gpt-sample\"]').click()");
        await Task.Delay(100);
        await Click("导入所选原价");
        await Check("!document.querySelector('dialog') && document.querySelector('.categories').innerText.includes('gpt-sample')");
        await Click("远程导入");
        await Click("预览原价");
        await Check("!document.querySelector('.prices tbody input:checked') && document.querySelector('.prices').innerText.includes('更新') && document.querySelector('.prices').innerText.includes('相同')");
        await Capture("price-update");
        await web.ExecuteScriptAsync("document.querySelector('[aria-label=\"选择 claude-test\"]').click()");
        await Task.Delay(120);
        await Click("导入所选原价");
        await Confirm();
        await Check("!document.querySelector('dialog') && !document.querySelector('.alert')");
        var models=JsonSerializer.SerializeToElement(ledger.ModelChanges(), Ledger.Json).GetProperty("models").EnumerateArray();
        if(models.Single(m=>m.GetProperty("name").GetString()=="claude-test").GetProperty("quote").GetProperty("prices").GetProperty("input").GetDecimal()!=3 ||
            ledger.Version(ledger.Get("Claude Code").Version!).Quotes["claude-test"].Prices.Input!=2)
            throw new Exception("pool import must not change group quotes");
        await Click("添加模型");
        await Check("[...document.querySelectorAll('.rates input')].map(x=>x.value).join(',')===',,,0'");
        File.WriteAllText(Path.Combine(home+"-source","models.jsonl"),
            JsonSerializer.Serialize(new {type="assistant",timestamp=DateTimeOffset.UtcNow.AddDays(-2),message=new {model="GPT_scan_only"}})+"\n");
        await Click("扫描本地");
        await Check("document.querySelector('dialog').innerText.includes('开始扫描') && !document.querySelector('dialog textarea')");
        await Click("开始扫描");
        await WaitForUi("document.querySelector('dialog')?.innerText.includes('重新扫描')");
        await Check("document.querySelector('dialog .choices')?.innerText.includes('gpt-scan-only')");
        await Capture("scan-local");
        await Click("取消全选");
        await Check("document.querySelector('dialog button.primary').disabled");
        await Click("全选");
        await Click("添加所选模型（1）");
        await WaitForUi("!document.querySelector('dialog') && document.querySelector('.categories').innerText.includes('gpt-scan-only')");
        await Click("添加模型");
        await Click("批量导入");
        await web.ExecuteScriptAsync("""
            const batch=document.querySelector('dialog textarea');
            batch.value='unit-demo,USD,1000000,2,10,0.2,1';batch.dispatchEvent(new Event('input'));
            """);
        await Click("预览报价");
        await Check("document.querySelector('dialog').innerText.includes('第 1 行')");
        await Click("确认导入");
        for(int wait=0;wait<40 && await web.ExecuteScriptAsync("!!document.querySelector('dialog')")=="true";wait++)await Task.Delay(50);
        await Check("!document.querySelector('dialog') && document.querySelector('.categories').innerText.includes('unit-demo')");
        await web.ExecuteScriptAsync("[...document.querySelectorAll('.category')].find(c=>c.innerText.includes('unit-demo')).querySelector('.link').click()");
        await Task.Delay(170);
        await Check("document.querySelector('dialog.grouped .members b').textContent==='unit-demo' && [...document.querySelectorAll('.rates input')].map(x=>x.value).join(',')==='2,10,0.2,1'");
        await Capture("model-editor");
        await web.ExecuteScriptAsync("document.querySelector('dialog details').open=true");
        await Click("添加整笔阶梯");
        await Click("272k");
        await Click("添加峰谷价格");
        await Click("周末");
        await Check("document.querySelector('dialog input[type=number]').value==='272' && document.querySelectorAll('.weekdays [aria-pressed=true]').length===2 && document.querySelectorAll('.hours button').length===24");
        await web.ExecuteScriptAsync("document.querySelector('.hours button:last-child').click();document.querySelector('.quote-pane').scrollTop=10000");
        await Task.Delay(160);
        await Capture("schedule");
        await Click("保存到模型池");
        await Check("!document.querySelector('.alert') && document.querySelectorAll('.hours [aria-pressed=true]').length===9");
        await web.ExecuteScriptAsync("document.querySelector('dialog button[aria-label=关闭]').click()");
        await Task.Delay(140);
        await Check("!document.querySelector('dialog')");
        await web.ExecuteScriptAsync("[...document.querySelectorAll('.category')].find(c=>c.innerText.includes('unit-demo')).querySelector('.link').click()");
        await Task.Delay(170);
        await Check("document.querySelector('dialog input[type=number]').value==='272' && document.querySelectorAll('.hours [aria-pressed=true]').length===9");
        await Click("移除整笔阶梯");
        await Click("移除峰谷价格");
        await Click("保存到模型池");
        await web.ExecuteScriptAsync("document.querySelector('dialog button[aria-label=关闭]').click()");
        await Task.Delay(140);
    }
}
#endif
