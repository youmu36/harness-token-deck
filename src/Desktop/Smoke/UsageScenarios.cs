#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    Task CheckWarningMarkers()=>
        Check("""
            ['缓存击穿','大量未命中'].every((text,index)=>{
              const bar=document.querySelector('.bar[aria-label*='+text+']');
              const marker=bar.querySelector(index?'.cache-loss':'.cache-bust');
              const column=bar.querySelector('i');
              const normal=document.querySelector('.bar:not(:has(em)) i');
              return Math.abs(marker.offsetHeight-bar.offsetHeight*.05)<1 && marker.offsetWidth>0 &&
                (index?column.offsetHeight>marker.offsetHeight:column.classList.contains('zero')) &&
                Math.abs(marker.getBoundingClientRect().bottom-bar.getBoundingClientRect().bottom)<1 &&
                getComputedStyle(marker).zIndex==='1' &&
                getComputedStyle(column).backgroundImage===getComputedStyle(normal).backgroundImage &&
                getComputedStyle(marker).backgroundImage!==getComputedStyle(column).backgroundImage;
            })
            """);
    async Task UsageScenarios()
    {
        await Check("document.querySelectorAll('.unit-line span').length===4 && !!document.querySelector('.balance-card') && document.querySelector('.trigger').textContent.includes('开始')");
        await Check("document.querySelector('[aria-label=当前价格组]').innerText.includes('0.8×')");
        await PriceSwitch(false);
        await Check("!document.querySelector('.trigger').innerText.includes('会话命中率') && document.querySelector('.trigger').innerText.includes('估算成本')");
        await CheckWarningMarkers();
        await Check("document.querySelector('.trigger').innerText.includes('TPS')&&!/上分钟|分钟均速/.test(document.body.innerText)");
        await web.ExecuteScriptAsync("document.querySelector('.trigger').click()");
        await Task.Delay(130);
        await Check("document.querySelectorAll('[role=option]').length===2 && [...document.querySelectorAll('[role=option]')].every(x=>x.innerText.includes('估算成本')&&x.innerText.includes('平均 TPS')&&x.innerText.includes('会话命中率'))");
        await Check("""
            [...document.querySelectorAll('.picker [role=option]')].every(x=>{
              const [head,stats]=x.children, t=stats.querySelector('[title$=" Token"]');
              const count=Number(t.title.replace(/,| Token/g,''));
              return x.clientWidth<=500 && x.children.length===2&&head.offsetHeight<=22&&stats.offsetHeight<=19&&
                x.scrollWidth<=x.clientWidth&&stats.scrollWidth<=stats.clientWidth&&
                t.innerText===Math.floor(count/1000000)+'.'+String(Math.floor(count/10000)%100).padStart(2,'0')+'M Token'
            })
            """);
        await Check("!document.querySelector('.group-menu')");
        await Capture("sessions");
        foreach(int size in new[]{760,1200,1280,1024})
        {
            Width+=size-int.Parse(await web.ExecuteScriptAsync("innerWidth"));
            await Task.Delay(170);
            await Check("""
                [...document.querySelectorAll('.session-stats')].length===2 &&
                [...document.querySelectorAll('.session-stats')].every(s=>s.clientHeight<=19&&s.scrollWidth<=s.clientWidth&&
                  s.getBoundingClientRect().left>document.querySelector('aside').getBoundingClientRect().right&&s.getBoundingClientRect().right<innerWidth)
                """);
        }
        await Check("[...document.querySelectorAll('.bar')].every(b=>!(/新增|总计|输出|上下文/.test(b.ariaLabel))) && !!document.querySelector('.bar[aria-label*=估算成本]')");
        await web.ExecuteScriptAsync("document.querySelector('[aria-selected=false]').click()");
        await Task.Delay(220);
        await Check("document.querySelectorAll('.bar i').length===1");
        await web.ExecuteScriptAsync("document.querySelector('.trigger').click()");
        await Task.Delay(120);
        await web.ExecuteScriptAsync("document.querySelector('[aria-selected=false]').click()");
        await Task.Delay(240);
        await Click("重算");
        await Check("document.querySelectorAll('.minute-picker>button').length===2 && !document.querySelector('input[type=datetime-local]')");
        await web.ExecuteScriptAsync("document.querySelector('.minute-picker>button').click()");
        await Task.Delay(140);
        await Check("document.querySelectorAll('.wheels [role=listbox]').length===2 && document.querySelector('.wheels [role=listbox]').clientHeight===160");
        await web.ExecuteScriptAsync("document.querySelectorAll('.wheels [role=option]')[2].click()");
        await Task.Delay(130);
        await Check("document.querySelectorAll('.wheels .spacer').length===2");
        await web.ExecuteScriptAsync("const minutes=document.querySelector('.wheels [role=listbox]:last-child');minutes.scrollTop=32*120");
        await Task.Delay(120);
        await Check("document.querySelector('.wheels').getBoundingClientRect().left>=document.querySelector('main').getBoundingClientRect().left");
        await Capture("range");
        await web.ExecuteScriptAsync("minutes.querySelectorAll('button')[119].click()");
        await Task.Delay(120);
        await Check("document.querySelector('.minute-picker>button').textContent.includes(':59')");
        await web.ExecuteScriptAsync("document.querySelector('.minute-picker>button').click()");
        await Task.Delay(100);
        await web.ExecuteScriptAsync("document.querySelector('.wheels [role=listbox]:last-child').dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowDown',bubbles:true}))");
        await Task.Delay(120);
        await Check("document.querySelector('.minute-picker>button').textContent.includes(':00')");
        await web.ExecuteScriptAsync("""
            const wheels=document.querySelector('.wheels'), list=wheels.querySelector('[role=listbox]');
            list.focus({preventScroll:true});list.scrollTop=172;
            const savedRange=document.querySelector('.minute-picker>button').textContent;
            const savedTotal=document.querySelector('.metric:nth-child(5) strong').title;
            """);
        await Task.Delay(100);
        await web.ExecuteScriptAsync("const savedScroll=list.scrollTop");
        web.WebMessageReceived+=CountRequests;
        var minute=ledger.Now/60000;
        var beforeRound=clock.State.Round;
        await Click("立即更新");
        await Task.Delay(300);
        if(clock.State.Round==beforeRound || minute==ledger.Now/60000 && (monitors!=0 || usageReads!=0))
            throw new Exception("empty scan must not reload usage or monitor within minute");
        const string pickerStable="wheels===document.querySelector('.wheels') && list.scrollTop===savedScroll && list===document.activeElement && document.querySelector('.minute-picker>button').textContent===savedRange";
        await Check(pickerStable);
        await balances.Refresh("connected");
        await Task.Delay(250);
        await Check(pickerStable);
        if(balanceReads==0)throw new Exception("missing live balance read");
        if(extended)
        {
            File.AppendAllText(Path.Combine(home+"-source","usage.jsonl"),JsonSerializer.Serialize(new
            {
                type="assistant",sessionId="local",timestamp=DateTimeOffset.UtcNow.ToString("O"),
                message=new {id="picker-update",model="claude-test",usage=new {input_tokens=12345,output_tokens=50}}
            })+"\n");
            var roundBefore=clock.State.Round;
            await Task.Delay(TimeSpan.FromSeconds(62));
            if(clock.State.Round!=roundBefore+2 || usageReads==0 || monitors==0)throw new Exception("scheduled picker update");
            await Check(pickerStable+" && document.querySelector('.metric:nth-child(5) strong').title!==savedTotal");
            await Capture("picker-after-tick");
        }
        web.WebMessageReceived-=CountRequests;
        if(fullReads!=0)throw new Exception("scan or balance fetched entire page");
        File.AppendAllText(Path.Combine(home,"resources.txt"),$"picker: usage {usageReads}, monitor {monitors}, balance {balanceReads}, full {fullReads}, scroll {await web.ExecuteScriptAsync("list.scrollTop")}\n");
        await web.ExecuteScriptAsync("list.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true}))");
        await Click("重算");
        await Click("重算");
        await web.ExecuteScriptAsync("const priceTarget=document.querySelector('[aria-label=目标报价]');priceTarget.selectedIndex=2;priceTarget.dispatchEvent(new Event('change'))");
        await Click("预览变更");
        await Check("document.body.innerText.includes('放弃预览')");
        if(ledger.PendingPreview()==null)throw new Exception("missing disk draft");
        await Click("重算");
        if(ledger.PendingPreview()!=null)throw new Exception("closed panel retained draft");
    }
}
#endif
