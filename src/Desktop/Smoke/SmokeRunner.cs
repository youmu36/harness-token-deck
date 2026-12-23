#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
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
