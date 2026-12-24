using Microsoft.Web.WebView2.Core;

namespace Deck;

internal partial class Shell
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool K32EmptyWorkingSet(IntPtr process);
    readonly CancellationTokenSource firstWindow=new();
    CancellationTokenSource? webCleanup;
    CancellationTokenSource? idleHost;
    void UpdateHostIdle()
    {
        idleHost?.Cancel();
        if(!hidden || closing || Option("--no-startup-trim"))return;
        idleHost=CancellationTokenSource.CreateLinkedTokenSource(ending.Token);
        _=ReleaseIdlePages(idleHost);
    }
    async Task ReleaseIdlePages(CancellationTokenSource request)
    {
        try
        {
            // Once per sustained hide, after the hot-restore window. Never interrupt a scan.
            await Task.Delay(10000,request.Token);
            if(!hidden || closing || idleHost!=request || clock.State.Busy || jobs.Count>0 ||
                view?.CoreWebView2?.IsSuspended!=true)return;
            ReleaseHostPages();
        }
        catch(Exception e) when(e is OperationCanceledException or System.ComponentModel.Win32Exception || ViewUnavailable(e)) { }
        finally
        {
            if(idleHost==request)idleHost=null;
            request.Dispose();
        }
    }
    static void ReleaseHostPages()
    {
        using var host=System.Diagnostics.Process.GetCurrentProcess();
        K32EmptyWorkingSet(host.Handle);
    }

    // After first paint, let startup scans and interactive reads finish. Bound the
    // wait to startup so that a long-running operation never starts periodic trims.
    async Task ReleaseStartupPages(CancellationToken token)
    {
        try
        {
            for(int attempt=0;attempt<8;attempt++)
            {
                await Task.Delay(attempt==0?4000:1500,token);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                if(token.IsCancellationRequested || hidden || closing)return;
                if(clock.State.Busy || jobs.Count!=0 || webReads.Count!=0 || loggingIn || importing!=null)continue;
                ReleaseHostPages();
                return;
            }
        }
        catch(Exception e) when(e is OperationCanceledException or System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
    void ScheduleWebCleanup()
    {
        if(closing || Option("--no-startup-trim"))return;
        webCleanup?.Cancel();
        webCleanup=CancellationTokenSource.CreateLinkedTokenSource(ending.Token);
        _=TrimOnce(webCleanup.Token,webCleanup);
    }
    bool painted;
    void ScheduleTrim()
    {
        if(painted || hidden || firstWindow.IsCancellationRequested || Option("--no-startup-trim"))return;
        painted=true;
        _=TrimOnce(firstWindow.Token);
        _=ReleaseStartupPages(firstWindow.Token);
    }
    async Task TrimOnce(CancellationToken token,CancellationTokenSource? cleanup=null)
    {
        try
        {
            await Task.Delay(2000,token);
            if(closing || token.IsCancellationRequested || hidden && cleanup==null || webReads.Count!=0 || loggingIn)return;
            var env=await environment.Value;
            var processes=cleanup==null?env.GetProcessInfos():
                (await env.GetProcessExtendedInfosAsync()).Where(p=>p.AssociatedFrameInfos.Count==0 &&
                    p.ProcessInfo.Kind==CoreWebView2ProcessKind.Renderer).Select(p=>p.ProcessInfo).ToArray();
            if(closing || token.IsCancellationRequested || webReads.Count!=0 || loggingIn)return;
            // Trim only unused renderers after login or rate reads. The main view shares this environment.
            foreach(var child in processes)
            {
                try
                {
                    using var process=System.Diagnostics.Process.GetProcessById(child.ProcessId);
                    if(process.ProcessName.Equals("msedgewebview2",StringComparison.OrdinalIgnoreCase))
                        K32EmptyWorkingSet(process.Handle);
                }
                catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        catch(Exception e) when(e is OperationCanceledException or InvalidOperationException or System.Runtime.InteropServices.COMException or NotImplementedException) { }
        finally
        {
            if(webCleanup==cleanup)webCleanup=null;
            cleanup?.Dispose();
        }
    }
    static bool Option(string name) => Environment.GetCommandLineArgs().Contains(name);
    static CoreWebView2EnvironmentOptions BrowserOptions()
    {
        // The runtime appends the caller's additional arguments itself. Never edit the process environment.
        var supplied=Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS")??"";
        var explicitGpu=supplied.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
            .Any(arg=>arg.Trim('"').Split('=')[0] is "--enable-gpu" or "--disable-gpu" or "--use-angle" or "--use-gl");
        return new CoreWebView2EnvironmentOptions(Option("--system-webview") || explicitGpu ? "" : "--disable-gpu");
    }
}
