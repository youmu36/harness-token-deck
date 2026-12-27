#if DEBUG
namespace Deck;

internal partial class Shell
{
    async Task LedgerSessionScenarios()
    {
        const string source="Claude Code";
        var events=Enumerable.Range(0,28).Select(i=>new Usage("page-"+i,"page-"+i,"claude-test",
            ledger.Now,new(100+i,50,0,20),1000)).ToList();
        ledger.Commit(ledger.Get(source),"fixture-pages",new(new(),events,false,0),false,null);
        Post(new {committed=true});
        await WaitForUi("document.querySelector('.trigger') && document.querySelector('.section')");
        await Task.Delay(250);
        web.WebMessageReceived+=CountRequests;
        await Check("!document.querySelector('.session-details')");
        await Click("▸ 会话明细");
        await Task.Delay(300);
        await CheckSessionDetails();
        await Check("document.querySelectorAll('.session-details summary').length===25");
        await Click("下一页");
        await WaitForUi("document.querySelector('.session-details .pagination')?.innerText.includes('第 2 页')");
        await Check("document.querySelectorAll('.session-details summary').length>0 && document.querySelectorAll('.session-details summary').length<25");
        await Click("近 24 小时");
        await Task.Delay(250);
        await CheckSessionDetails();
        await Check("document.querySelectorAll('.session-details summary').length===25 && document.querySelector('.session-details .pagination').innerText.includes('第 1 页')");
        if(ledgerSessions!=3)throw new Exception("extra session reads "+ledgerSessions);
        await web.ExecuteScriptAsync("document.querySelector('.session-details').scrollIntoView({block:'start'})");
        await Capture("ledger-sessions");
        Width=780;
        await Task.Delay(280);
        await Check("document.querySelector('.session-details').scrollWidth<=document.querySelector('.session-details').clientWidth");
        await Capture("ledger-narrow");
        await Click("▾ 会话明细");
        await Click("今天");
        await Check("!document.querySelector('.session-details')");
        if(ledgerSessions!=3)throw new Exception("a closed panel reloaded");
        web.WebMessageReceived-=CountRequests;
        Width=1240;
        await Click("数据统计与分析");
        await ReportScenarios();
        File.WriteAllText(Path.Combine(home,"smoke.txt"),"OK: session metrics, 25-row pages, range reset, ledger lazy loading, narrow layout, filters, report branches");
    }
    Task CheckSessionDetails()=>Check("""
        [...document.querySelectorAll('.session-details summary')].length>0 &&
        [...document.querySelectorAll('.session-details summary')].every(s=>
            ['开始','会话命中率','平均 TPS','Token','估算'].every(t=>s.innerText.includes(t)))
        """);
}
#endif
