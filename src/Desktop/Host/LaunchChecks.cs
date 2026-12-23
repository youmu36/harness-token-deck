using System.Windows.Media;
using Forms = System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace Deck;

internal partial class Shell
{
    async void VerifyLaunch()
    {
        WindowStartupLocation=WindowStartupLocation.Manual; Left=-15000; Top=0; ShowInTaskbar=false;
        OpenWindow();
        try
        {
            for(int i=0;i<200;i++)
            {
                await Task.Delay(100);
                if(view?.CoreWebView2 is { } web &&
                    await web.ExecuteScriptAsync("!!document.querySelector('.shell[data-ready] .monitor') && !document.querySelector('.alert')")=="true")
                {
                    if(Option("--verify-installed"))
                    {
                        await web.ExecuteScriptAsync("document.querySelector('nav button[title=设置]').click()");
                        for(int step=0;step<50;step++)
                        {
                            if(await web.ExecuteScriptAsync("[...document.querySelectorAll('main button')].some(b=>b.innerText==='卸载 Harness Token Deck'&&!b.disabled)")=="true")break;
                            if(step==49){Exit(4);return;}
                            await Task.Delay(100);
                        }
                    }
                    Stage("ready");
                    File.WriteAllLines(Path.Combine(home,"stages.txt"),stages);
                    RecordResources("ready",web);
                    Exit(0); return;
                }
            }
        }
        catch(Exception) { }
        Exit(3);
    }
    void RecordResources(string phase,CoreWebView2 web)
    {
        using var host=System.Diagnostics.Process.GetCurrentProcess();
        var elapsed=DateTime.Now-host.StartTime;
        long browser=0,working=0;int processes=0;
        foreach(var child in web.Environment.GetProcessInfos())
        {
            try
            {
                using var process=System.Diagnostics.Process.GetProcessById(child.ProcessId);
                browser+=process.PrivateMemorySize64;working+=process.WorkingSet64;processes++;
            }
            catch(Exception e) when(e is ArgumentException or InvalidOperationException) { }
        }
        File.AppendAllText(Path.Combine(home,"resources.txt"),
            $"{phase} {elapsed.TotalMilliseconds:0}ms host private {host.PrivateMemorySize64/1048576} MiB WS {host.WorkingSet64/1048576} MiB; WebView2 {processes} private {browser/1048576} MiB WS {working/1048576} MiB{Environment.NewLine}");
    }
}
