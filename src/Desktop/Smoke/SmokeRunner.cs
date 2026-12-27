#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    async Task MarkerScenarios()
    {
        await CheckWarningMarkers();
        await Capture("markers");
        await web.ExecuteScriptAsync("document.querySelector('button[aria-label=深色模式]').click()");
        await Task.Delay(320);
        await CheckWarningMarkers();
        await Capture("markers-dark");
        await web.ExecuteScriptAsync("[...document.querySelectorAll('.sources button')].find(b=>b.title.startsWith('Codex ·')).click()");
        await Task.Delay(300);
        await Check("""
            (()=>{
                const bar=document.querySelector('.bar[aria-label*=上下文压缩]');
                const marker=bar?.querySelector('.context-compact');
                return !!marker && getComputedStyle(marker).backgroundImage.includes('rgb(255, 138, 29)') && !bar.querySelector('i') && Math.abs(marker.offsetHeight-bar.offsetHeight*.05)<1 &&
                    document.querySelectorAll('.bar em').length===1 && bar.ariaLabel.includes('命中率 —');
            })()
            """);
        await Capture("markers-compact");
        await Click("供应商与钱包");
        await Click("钱包");
        await web.ExecuteScriptAsync("[...document.querySelectorAll('.account')].find(b=>b.textContent.includes('远程样例')).click()");
        await Task.Delay(230);
        await Click("资金流水");
        await CheckRemoteConsumption();
        await Click("日记账本");
        await Check("document.body.innerText.includes('远程日账')");
        await CheckDeviceDiary();
        await Capture("markers-diary");
        File.WriteAllText(Path.Combine(home,"smoke.txt"),"OK: minute markers, remote-only consumption, diary");
    }

    async void Smoke(bool extended)
    {
        this.extended=extended;
        WindowStartupLocation = WindowStartupLocation.Manual; Left = -15000; Top = 0; ShowInTaskbar = false;
        OpenWindow();
        try
        {
            for (int i = 0; i < 200; i++)
            {
                await Task.Delay(100);
                if (view?.CoreWebView2 is not { } ready || await ready.ExecuteScriptAsync("!!document.querySelector('.monitor')") != "true") continue;
                web=ready;
                if(Option("--sync"))
                {
                    await CloudScenarios();
                    Exit(0);return;
                }
                if(Option("--wallet-v2"))
                {
                    await WalletWizardScenarios();
                    Exit(0);return;
                }
                if(Option("--sessions"))
                {
                    await LedgerSessionScenarios();
                    Exit(0);return;
                }
                if(Option("--markers"))
                {
                    await MarkerScenarios();
                    Exit(0);
                    return;
                }
                if(Option("--memory") || Option("--early-memory"))
                {
                    await StartupResources();
                    Exit(0);
                    return;
                }
                try
                {
                    await LayoutScenarios();
                    await UsageScenarios();
                    await NavigationScenarios();
                    await GroupingScenarios();
                    await LifetimeScenarios();
                }
                finally {web.WebMessageReceived-=CountRequests;}
                Exit(0); return;
            }
            throw new TimeoutException();
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(home,"failure.txt"),ex.ToString()); Exit(2); }
    }
}
#endif
