#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    async Task LifetimeScenarios()
    {
        // Keep all three restore assertions away from a scheduled 30 s tick.
        // Two 62 s intervals and the restore checks shift the phase by about 6 s.
        var untilTick=clock.State.Deadline-ledger.Now;
        if(untilTick is >=0 and <10000) await Task.Delay((int)untilTick+300);
        var picked=await web.ExecuteScriptAsync("document.querySelector('.trigger b')?.innerText");
        var browser=web.BrowserProcessId;
        for(int toggle=0;toggle<6;toggle++){Hide();await Task.Delay(toggle%2==0?60:490);OpenWindow();await Task.Delay(50);}
        if(browser!=web.BrowserProcessId || picked!=await web.ExecuteScriptAsync("document.querySelector('.trigger b')?.innerText"))
            throw new Exception("rapid restore changed browser or session");
        var round = clock.State.Round; Hide(); await Task.Delay(350); OpenWindow(); await Task.Delay(350);
        if (view!.CoreWebView2 != web || clock.State.Round != round || hiddenTrims!=0) throw new Exception("hot restore failed");
        await Check("document.querySelectorAll('.bar i').length>45");
        string status="OK: layouts, navigation, theme, decimal edits, restore";
        if(extended)
        {
            await web.ExecuteScriptAsync("[...document.querySelectorAll('button')].find(x=>x.textContent==='价格与模型').click()");
            await Task.Delay(300);
            await web.ExecuteScriptAsync("const draft=document.querySelector('[aria-label=新分组]');draft.value='保留草稿';draft.dispatchEvent(new Event('input'))");
            await Check("document.querySelector('[aria-label=新分组]')?.value==='保留草稿'");
            ledger.Save(ledger.Settings with { Interval=1 });
            var activeGroup=ledger.Publish("connected","后台同步",1,["claude-test"]);
            ledger.Switch("Claude Code",activeGroup.Id);
            foreach(bool minimize in new[]{true,false})
            {
                var priorTrims=hiddenTrims;
                if(minimize) WindowState=WindowState.Minimized; else Hide();
                var initial=clock.State.Round;
                var prior=ledger.Get("Claude Code").Revision;
                var observed=ledger.Remote("connected")?.Last?.At??0;
                File.AppendAllText(Path.Combine(home+"-source","usage.jsonl"),JsonSerializer.Serialize(new
                {
                    type="assistant",sessionId="background",timestamp=DateTimeOffset.UtcNow.ToString("O"),
                    message=new {id="extra-"+initial,model="claude-test",usage=new {input_tokens=2,output_tokens=1}}
                })+"\n");
                await Task.Delay(TimeSpan.FromSeconds(62));
                if(hiddenTrims-priorTrims!=(Option("--no-startup-trim")?0:1))
                    throw new Exception("expected one idle trim per sustained hide");
                if(!(ledger.Remote("connected")?.Last?.At>observed))throw new Exception("missing remote refresh");
                Menu();
                if(!tray.ContextMenuStrip!.Items.OfType<System.Windows.Forms.ToolStripMenuItem>().Any(x=>!x.Enabled&&x.Text=="倍率演示 · 远程 10.00 USD"))
                    throw new Exception("tray did not reflect background usage");
                if(!web.IsSuspended || web.BrowserProcessId!=browser)throw new Exception($"missing suspension or changed process, minimized={minimize}, visibility={view!.Visibility}, state={WindowState}, hidden={hidden}, suspended={web.IsSuspended}, pid={browser}->{web.BrowserProcessId}");
                RecordResources(minimize?"minimized":"tray",web);
                var current=clock.State.Round;
                if(!hidden || current<initial+2 || ledger.Get("Claude Code").Revision<=prior) throw new Exception("background collection");
                OpenWindow(); await Task.Delay(500);
                if(web.IsSuspended || view!.CoreWebView2!=web || hidden || clock.State.Round!=current)
                    throw new Exception($"restore failed: minimized={minimize}, hidden={hidden}, same view={view!.CoreWebView2==web}, rounds {current}->{clock.State.Round}, next={clock.State.Deadline-ledger.Now}ms");
                await Check("document.querySelector('[aria-label=新分组]')?.value==='保留草稿' && document.querySelector('main').offsetWidth>0");
                status+=$" | {(minimize?"minimized":"tray")} 62s rounds {initial}->{current}, draft retained";
            }
        }
        File.WriteAllText(Path.Combine(home,"smoke.txt"),status);
    }
}
#endif
