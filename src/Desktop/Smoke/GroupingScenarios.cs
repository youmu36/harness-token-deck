#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    async Task GroupingScenarios()
    {
        await Task.Delay(3600);
        await Capture("dark");
        await PriceSwitch(true);
        var standard=ledger.Links().Single(l=>l.Provider=="connected").GroupId!;
        var ordinary=ledger.Version(ledger.Get("Claude Code").Version!).GroupId;
        ledger.Bind("demo","New API","https://second.invalid","22");
        ledger.SetGroupKey(ordinary,new("ordinary","••••"));
        ledger.LinkToken(ledger.Target("demo",ordinary),1,null,new("first",.8m),false,false);
        ledger.IdentifyProvider=(_,tag)=>new(tag=="main"?ordinary:standard,0);
        Post(new {refresh=true});
        await Task.Delay(250);
        async Task CheckAutomatic(string source,string? reason)
        {
            await web.ExecuteScriptAsync($"[...document.querySelectorAll('.sources button')].find(b=>b.title.startsWith('{source} ·')).click()");
            await Task.Delay(180);
            await Check($"document.querySelector('h1').innerText==='{source}' && document.querySelector('.group-bar .check input')?.disabled==={(reason!=null?"true":"false")} && (document.querySelector('#auto-reason')?.textContent??'')==='{reason}'");
        }
        await CheckAutomatic("Codex","请先启用来源");
        await CheckAutomatic("Zcode","请先启用来源");
        await CheckAutomatic("WorkBuddy","仅支持手动选组");
        await CheckAutomatic("DeepSeek Harness",null);
        var dsh=ledger.Get("DeepSeek Harness");
        ledger.Configure(dsh.Name,dsh.Root,true,true,false);
        Post(new {refresh=true});
        await Task.Delay(230);
        await CheckAutomatic(dsh.Name,"请先恢复采集");
        ledger.Configure(dsh.Name,dsh.Root,true,false,false);
        Post(new {refresh=true});
        await Task.Delay(230);
        await CheckAutomatic("Claude Code",null);
        await web.ExecuteScriptAsync("document.querySelector('main label.check input').click()");
        await Task.Delay(300);
        await Check("!document.querySelector('[aria-label=当前价格组]') && !!document.querySelector('[aria-label=识别详情]')");
        await web.ExecuteScriptAsync("document.querySelector('[aria-label=识别详情]').click()");
        await Task.Delay(180);
        await Check("document.querySelector('dialog').innerText.includes('完整密钥') && !document.querySelector('dialog input') && !document.body.textContent.includes('绑定标识')");
        await Capture("route");
        await web.ExecuteScriptAsync("document.querySelector('dialog [aria-label=关闭]').click()");
        await Task.Delay(160);
        await Check("!document.querySelector('.trigger').innerText.includes('最近请求')");
        var addedAt=DateTimeOffset.UtcNow.AddMilliseconds(-20);
        File.AppendAllLines(Path.Combine(home+"-source","usage.jsonl"),new[]{"main","second","main"}.Select((tag,i)=>
            JsonSerializer.Serialize(new {type="assistant",sessionId=tag=="main"?"local":"parallel",provider=tag,
                timestamp=addedAt.AddMilliseconds(i).ToString("O"),
                message=new {id="verify-order-"+i,model="claude-test",usage=new {input_tokens=20,output_tokens=2}}})));
        await Task.Run(()=>ledger.Scan(true,default));
        Post(new {refresh=true});
        await Task.Delay(400);
        await Check("document.querySelector('[aria-label=识别详情]').innerText.includes('示例账户') && document.querySelector('.additional').innerText.includes('倍率演示') && document.querySelectorAll('.balance-card').length===1 && !document.body.innerText.includes('余额供应商')");
        await web.ExecuteScriptAsync("document.querySelector('.balance-card').click()");
        await Task.Delay(150);
        const string balanceOrder="[...document.querySelectorAll('.balance-menu [role=option] span')].map(x=>x.innerText).join('/')==='示例账户/倍率演示'";
        await Check(balanceOrder+" && document.querySelector('.balance-card').innerText.includes('示例账户')");
        await Capture("auto-parallel");
        await web.ExecuteScriptAsync("document.querySelectorAll('.balance-menu [role=option]')[1].click()");
        Post(new {balances=true});
        await Task.Delay(250);
        Post(new {refresh=true});
        await Task.Delay(250);
        await Check("document.querySelector('.balance-card').innerText.includes('倍率演示') && document.querySelector('[aria-label=识别详情]').innerText.includes('示例账户') && !document.querySelector('.balance-menu')");
        await web.ExecuteScriptAsync("document.querySelector('main label.check input').click()");
        await Task.Delay(300);
        await Check("!document.querySelector('[aria-label=识别详情]') && !!document.querySelector('[aria-label=当前价格组]') && document.querySelector('.balance-card').innerText.includes('示例账户') && !document.querySelector('.balance-card[aria-haspopup]')");
        await web.ExecuteScriptAsync("group=document.querySelector('[aria-label=当前价格组]');group.click()");
        await Task.Delay(150);
        await Check("document.querySelector('.group-menu').innerText.includes('切换') && document.querySelector('.group-menu').innerText.includes('勾选')");
        await web.ExecuteScriptAsync("[...document.querySelectorAll('.group-menu .choice')].find(x=>x.innerText.includes('倍率演示')).querySelector('[aria-pressed]').click()");
        await Task.Delay(320);
        await Check("document.querySelectorAll('.balance-card[aria-haspopup]').length===1 && group.textContent.includes('示例账户') && document.querySelector('.additional').innerText.includes('倍率演示')");
        await Capture("group-display");
        await web.ExecuteScriptAsync("var pickGroup=document.querySelector('.group-menu select');pickGroup.selectedIndex=2;pickGroup.dispatchEvent(new Event('change'))");
        await Confirm("确认指定");
        await Task.Delay(180);
        await web.ExecuteScriptAsync("if(!document.querySelector('.group-menu'))group.click()");
        await Task.Delay(130);
        await Check("document.querySelector('.group-menu select').selectedIndex===2");
        await web.ExecuteScriptAsync("document.querySelectorAll('.group-menu .choice')[1].querySelector('button').click()");
        await Confirm("确认切换");
        await Check("group.textContent.includes('倍率演示') && !document.querySelector('main label.check input').checked && document.querySelector('.balance-card').innerText.includes('示例账户')");
        await web.ExecuteScriptAsync("document.querySelector('.balance-card').click()");
        await Task.Delay(140);
        await Check(balanceOrder);
        await web.ExecuteScriptAsync("document.querySelectorAll('.balance-menu [role=option]')[1].click()");
        await Task.Delay(120);
        await Check("document.querySelector('.balance-card').innerText.includes('倍率演示')");
        await web.ExecuteScriptAsync("group.click()");
        await Task.Delay(140);
        await web.ExecuteScriptAsync("document.querySelectorAll('.group-menu .choice')[0].querySelector('[aria-pressed]').click()");
        await Confirm("确认切换");
        await Check("group.textContent.includes('示例账户') && document.querySelectorAll('.balance-card').length===1 && document.querySelector('.balance-card').innerText.includes('示例账户') && !document.querySelector('.balance-card[aria-haspopup]')");
        RecordResources("foreground",web);
    }
}
#endif
