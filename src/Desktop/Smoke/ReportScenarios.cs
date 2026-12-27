#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    async Task ReportScenarios()
    {
        SeedReportPages();
        Post(new {committed=true});
        await Task.Delay(260);
        web.WebMessageReceived+=CountRequests;
        await Click("刷新报表");
        if(sessionReads!=0)throw new Exception("unexpected session query");
        await Click("会话明细");
        await web.ExecuteScriptAsync("document.querySelector('[aria-label=筛选]').click()");
        await Task.Delay(120);
        await web.ExecuteScriptAsync("document.querySelector('[aria-label=包含今天]').click()");
        await Click("应用");
        await Task.Delay(420);
        await Check("!!document.querySelector('main details summary') && !document.querySelector('.alert')");
        await web.ExecuteScriptAsync("document.querySelector('main details summary').click()");
        await Task.Delay(110);
        await Check("document.querySelector('main details[open]').innerText.includes('分支 1')");
        await CheckSessionDetails();
        await Capture("session-details");
        if(Option("--sessions"))
        {
            await Check("document.querySelectorAll('.session-details summary').length===25");
            await Click("下一页");
            await WaitForUi("document.querySelector('.session-details .pagination')?.innerText.includes('第 2 页')");
            await Check("!document.querySelector('.session-details details[open]')");
            await Click("上一页");
            await WaitForUi("document.querySelectorAll('.session-details summary').length===25");
        }
        await Click("用量概览");
        await web.ExecuteScriptAsync("""
            const historyDay=document.querySelector('[aria-label=展开账务日]');
            historyDay.selectedIndex=3;historyDay.dispatchEvent(new Event('change'));
            document.querySelector('[aria-label=模型表排序]').value='total';
            document.querySelector('[aria-label=模型表排序]').dispatchEvent(new Event('change'));
            """);
        await Task.Delay(350);
        await Check("document.querySelectorAll('main tbody').length===2 && !document.querySelector('.alert')");
        web.WebMessageReceived-=CountRequests;
        if(sessionReads<1)throw new Exception("no session query");
        analysisReads=0;
    }
}
#endif
