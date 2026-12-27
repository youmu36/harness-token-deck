#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    async Task AnalysisScenarios()
    {
        await web.ExecuteScriptAsync("document.querySelector('[aria-label=筛选]').click()");
        await Task.Delay(120);
        await Check("!document.querySelector('[aria-label=包含今天]').checked");
        web.WebMessageReceived+=CountRequests;
        for(int n=0;n<10;n++)
        {
            Post(new {committed=true,balances=true});
            Post(new {publication=new Publication(n+100,[Rules.Day(ledger.Now,ledger.Settings.Offset)],false,true,ledger.Now)});
            await Task.Delay(65);
        }
        await Task.Delay(250);
        web.WebMessageReceived-=CountRequests;
        if(analysisReads!=0)throw new Exception("today-only notifications refreshed history");
        File.AppendAllText(Path.Combine(home,"resources.txt"),$"history reads for ten current-day notifications: {analysisReads}\n");
        await web.ExecuteScriptAsync("document.querySelector('[aria-label=包含今天]').click()");
        web.WebMessageReceived+=CountRequests;
        await web.ExecuteScriptAsync("""
            const origin=document.querySelector('[aria-label=来源]');
            origin.selectedIndex=1;origin.dispatchEvent(new Event('change'));
            origin.selectedIndex=0;origin.dispatchEvent(new Event('change'));
            """);
        await Task.Delay(120);
        if(analysisReads!=0)throw new Exception("draft read before apply");
        await Click("应用");await Task.Delay(260);
        web.WebMessageReceived-=CountRequests;
        if(analysisReads!=1)throw new Exception($"expected one overview on apply, got {analysisReads}");
        await Check("!!document.querySelector('.donut') && !!document.querySelector('.trend path')");
        await web.ExecuteScriptAsync("document.querySelector('[aria-label=筛选]').click()");
        await Task.Delay(160);
        await Check("document.querySelector('[aria-label=价格组]').options.length===9 && document.querySelector('[aria-label=价格组]').textContent.includes('标准文本') && !/\\bv[0-9]/.test(document.querySelector('[aria-label=价格组]').textContent)");
        await Click("取消");
        await Check("document.querySelectorAll('.legends button').length>0 && !document.querySelector('details:not([open]) tbody tr')");
        analysisReads=0;web.WebMessageReceived+=CountRequests;
        await web.ExecuteScriptAsync("document.querySelector('.legends button').click()");
        await Task.Delay(100);
        await Check("!document.querySelector('.trend path')");
        await Check("document.querySelector('.readout').innerText.includes('已隐藏所有曲线')");
        await web.ExecuteScriptAsync("document.querySelector('.legends button').click()");
        await Task.Delay(100);
        web.WebMessageReceived-=CountRequests;
        if(analysisReads!=0)throw new Exception("legend changed the query");
        await Check("!!document.querySelector('.trend path')");
        await web.ExecuteScriptAsync("document.querySelector('.trend').focus();document.querySelector('.trend').dispatchEvent(new KeyboardEvent('keydown',{key:'End',bubbles:true}))");
        await Task.Delay(120);
        await Check("document.querySelector('.trend').getAttribute('aria-valuenow')==='6'");
        await Check("document.querySelector('.readout time') && getComputedStyle(document.querySelector('.readout b')).color===getComputedStyle(document.querySelector('.trend path')).stroke");
        await Capture("analysis");
        await Click("按价格组");
        await web.ExecuteScriptAsync("""
            const curve=document.querySelector('.trend'),bounds=curve.getBoundingClientRect();
            curve.dispatchEvent(new MouseEvent('mousemove',{clientX:bounds.right-5,clientY:bounds.top+10}));
            """);
        await Task.Delay(120);
        await Check("""
            (()=>{
              const readout=document.querySelector('.readout'), style=getComputedStyle(readout);
              const values=[...readout.querySelectorAll('span')], paths=curve.querySelectorAll('path');
              return values.length>0 && values.length===paths.length && parseFloat(style.fontSize)>=16 &&
               style.borderTopStyle==='solid' && style.backgroundColor==='rgba(0, 0, 0, 0)' &&
               values.every((el,i)=>getComputedStyle(el).color===getComputedStyle(paths[i]).stroke) &&
               readout.scrollWidth<=readout.clientWidth+1;
            })()
            """);
        await Capture("trend-values");
        await Click("总体");
        analysisReads=0;web.WebMessageReceived+=CountRequests;
        await Click("缓存");await Click("成本");await Click("缓存");await Click("成本");
        if(analysisReads!=1)throw new Exception("repeated overview reads "+analysisReads);
        Post(new {publication=new Publication(long.MaxValue,[Rules.Day(ledger.Now,ledger.Settings.Offset)],false,false,ledger.Now)});
        await Task.Delay(350);
        if(analysisReads!=2)throw new Exception("provisional day did not invalidate visible result");
        web.WebMessageReceived-=CountRequests;
        await AnalysisDetailsScenarios();
    }
}
#endif
