#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    async Task AnalysisDetailsScenarios()
    {
        await web.ExecuteScriptAsync("""
            const reportFilter=document.querySelector('[aria-label=筛选]');
            const reportMain=document.querySelector('main');
            const reportTotal=document.querySelector('.graph b').innerText;
            const reportTables=document.querySelectorAll('main details');
            reportTables[1].open=true;
            """);
        await Task.Delay(250);
        await Click("下一页");
        await Check("reportTables[1].innerText.includes('第 2 页') && reportTables[1].innerText.includes('table-36')");
        await web.ExecuteScriptAsync("""
            const rankingButton=document.querySelector('.ranking button');
            reportTables[1].querySelector('.table').scrollTop=80;
            rankingButton.focus();reportMain.scrollTop=800;
            """);
        await Task.Delay(110);
        await Check("document.querySelector('.scope').getBoundingClientRect().top>=0 && reportTables[1].querySelector('.table').scrollTop>0");
        await web.ExecuteScriptAsync("const priorTop=reportMain.scrollTop,priorTableTop=reportTables[1].querySelector('.table').scrollTop;rankingButton.click()");
        await Task.Delay(220);
        await Check("reportTables[1].innerText.includes('返回概览') && reportTables[1].querySelectorAll('tbody tr').length===1");
        await web.ExecuteScriptAsync("const localSearch=document.querySelector('[aria-label=模型表搜索]');localSearch.value='table-35';localSearch.dispatchEvent(new Event('input'))");
        await Task.Delay(350);
        await Check("reportTables[1].innerText.includes('无匹配记录') && reportTables[1].innerText.includes('table-35')");
        await Click("返回概览");
        await Check("""
            reportTables[1].innerText.includes('第 2 页') && document.querySelector('.graph b').innerText===reportTotal &&
            document.querySelector('[aria-label=模型表搜索]').value==='' && document.activeElement===rankingButton &&
            Math.abs(reportMain.scrollTop-priorTop)<2 && Math.abs(reportTables[1].querySelector('.table').scrollTop-priorTableTop)<2
            """);
        await web.ExecuteScriptAsync("reportTables[1].open=false;reportFilter.click()");
        await Task.Delay(150);
        await web.ExecuteScriptAsync("""
            const filterSource=document.querySelector('[aria-label=来源]');
            filterSource.value='Codex';filterSource.dispatchEvent(new Event('change'));reportFilter.click();
            """);
        await Task.Delay(130);
        await Check("reportFilter.innerText.includes('未应用') && document.querySelector('.graph b').innerText===reportTotal");
        await web.ExecuteScriptAsync("reportFilter.click()");
        await Task.Delay(130);
        await web.ExecuteScriptAsync("document.querySelector('#filters').dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true}))");
        await Task.Delay(100);
        await Check("!reportFilter.innerText.includes('未应用') && document.activeElement===reportFilter");
        foreach(var topic in new[]{"TPS","性价比"})
        {
            await Click(topic);
            await Check("!!document.querySelector('button.compare-line') && !document.querySelector('.alert')");
            await web.ExecuteScriptAsync("document.querySelector('button.compare-line').click()");
            await Task.Delay(300);
            await Check("!!document.querySelector('div.compare-line') && !document.querySelector('.alert')");
            if(topic=="性价比"){
                await Check("!document.querySelector('.comparison').innerText.includes('TPS') && document.querySelector('.comparison').innerText.includes('万 Token / USD')");
                await Click("标准化比较");
                await Task.Delay(200);
                await Check("!!document.querySelector('.comparison strong')");
                await web.ExecuteScriptAsync("document.querySelector('button.compare-line').click()");
                await Task.Delay(350);
                analysisReads=0;web.WebMessageReceived+=CountRequests;
                await web.ExecuteScriptAsync("""
                    const loadInput=document.querySelector('[aria-label=普通输入]');
                    for(const n of [1,100,10000]){loadInput.value=n;loadInput.dispatchEvent(new Event('input'))}
                    """);
                await Task.Delay(400);
                web.WebMessageReceived-=CountRequests;
                if(analysisReads!=1)throw new Exception("load change did not coalesce in model detail");
                await Check("!!document.querySelector('div.compare-line') && document.querySelector('.comparison').innerText.includes('返回概览')");
                await web.ExecuteScriptAsync("reportFilter.click()");
                await Task.Delay(140);
                await Check("['时间窗','包含今天','来源'].every(n=>document.querySelector('[aria-label='+n+']').disabled)");
                await Click("恢复默认");await Click("应用");
                await Click("实际使用");
                await Check("document.querySelector('.summary').innerText.includes('暂计')");
            }
            await Capture(topic=="TPS"?"speed":"value");
        }
        await Click("缓存");
        await Check("!!document.querySelector('.trend path') && !document.querySelector('.alert')");
        await Click("按价格组");
        await web.ExecuteScriptAsync("document.querySelector('.trend').focus();document.querySelector('.trend').dispatchEvent(new KeyboardEvent('keydown',{key:'End',bubbles:true}))");
        await Task.Delay(120);
        await Check("""
            (()=>{
              const labels=[...document.querySelectorAll('.readout span')], paths=document.querySelectorAll('.trend path');
              return labels.length>=2 && labels.length===paths.length &&
                new Set(labels.map(el=>getComputedStyle(el).color)).size>=2 &&
                labels.every((el,i)=>getComputedStyle(el).color===getComputedStyle(paths[i]).stroke);
            })()
            """);
        await Capture("cache-values");
        await Click("查看曲线数据表");
        await Check("[...document.querySelectorAll('.graph .table td')].some(c=>c.innerText==='0%') && document.querySelector('.graph .table').innerText.includes('—')");
        await Click("查看组内模型");
        await Check("!!document.querySelector('details[open] tbody') && document.querySelector('details[open]').innerText.includes('返回概览')");
        await Click("返回概览");
        await Check("!document.querySelector('details[open]') && !document.querySelector('details tbody')");
        File.AppendAllText(Path.Combine(home,"resources.txt"),"two table reads, page 2 drill and return, draft Esc, simulation debounce, missing and zero series OK\n");
    }
}
#endif
