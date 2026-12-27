using Microsoft.Web.WebView2.Core;

namespace Deck;

internal partial class Shell
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool K32EmptyWorkingSet(IntPtr process);
    CancellationTokenSource? windowCleanup,webCleanup;
    bool painted,startupWebDone,startupHostDone,hiddenCleaned;
#if DEBUG
    int hiddenTrims,webGroupTrims,webIdleTrims;
#endif
    bool BusyForCleanup=>clock.State.Busy || choosingCloud || jobs.Count!=0 || webReads.Count!=0 || loggingIn || collectingReceipts ||
        importing!=null || priceRequest!=null || balances.Busy || receipts.Busy || factors.Busy;

    static void ReleaseHostPages()
    {
        using var host=System.Diagnostics.Process.GetCurrentProcess();
        K32EmptyWorkingSet(host.Handle);
    }

    static void ReleaseWebPages(System.Collections.Generic.IEnumerable<CoreWebView2ProcessInfo> processes)
    {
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

    void ScheduleTrim()
    {
        if(painted)return;
        painted=true;
        if(!hidden)ScheduleWindowCleanup();
    }

    // One cancellable request per visibility interval. A short hide defers any
    // unfinished startup work. A sustained hide covers both startup trims.
    void ScheduleWindowCleanup()
    {
        windowCleanup?.Cancel();
        hiddenCleaned=false;
        if(closing || Option("--no-startup-trim") || !hidden && (!painted || startupHostDone && startupWebDone))return;
        windowCleanup=CancellationTokenSource.CreateLinkedTokenSource(ending.Token);
        _=ReleaseWindowPages(windowCleanup,hidden);
    }

    async Task ReleaseWindowPages(CancellationTokenSource request,bool background)
    {
        try
        {
            // Bound retries when a scan or login overlaps the first idle opportunity.
            for(int attempt=0;attempt<8;attempt++)
            {
                var delay=background && attempt==0 ? 10000 : !background && attempt<2 ? 2000 : 1500;
                await Task.Delay(delay,request.Token);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                if(closing || request.IsCancellationRequested || windowCleanup!=request || hidden!=background)return;
                if(view?.CoreWebView2 is not {} core || BusyForCleanup || background && !core.IsSuspended)continue;
                if(background || !startupWebDone)
                {
                    webCleanup?.Cancel();
                    ReleaseWebPages(core.Environment.GetProcessInfos());
                    startupWebDone=true;
                }
                if(background || !startupHostDone && attempt>0)
                {
                    ReleaseHostPages();
                    startupHostDone=true;
                }
                if(startupHostDone && startupWebDone)
                {
                    hiddenCleaned=background;
#if DEBUG
                    if(background)hiddenTrims++;
#endif
                    return;
                }
            }
        }
        catch(Exception e) when(e is OperationCanceledException or System.ComponentModel.Win32Exception || ViewUnavailable(e)) { }
        finally
        {
            if(windowCleanup==request)windowCleanup=null;
            request.Dispose();
        }
    }

    void ScheduleWebCleanup()
    {
        if(closing || Option("--no-startup-trim"))return;
        webCleanup?.Cancel();
        webCleanup=CancellationTokenSource.CreateLinkedTokenSource(ending.Token);
        _=ReleaseAfterWebRead(webCleanup);
    }

    async Task ReleaseAfterWebRead(CancellationTokenSource request)
    {
        try
        {
            await Task.Delay(2000,request.Token);
            if(closing || request.IsCancellationRequested || webReads.Count!=0 || loggingIn || collectingReceipts)return;
            var env=await environment.Value;
            if(closing || request.IsCancellationRequested || webReads.Count!=0 || loggingIn || collectingReceipts)return;
            // A pending hidden-window trim owns the whole group. After a later
            // rate lookup, only trim the group if the main view is still asleep.
            // A tray-only launch has no main renderer or window cleanup timer.
            if((view==null || hidden && hiddenCleaned && view.CoreWebView2?.IsSuspended==true) && !BusyForCleanup)
            {
                ReleaseWebPages(env.GetProcessInfos());
#if DEBUG
                webGroupTrims++;
#endif
                return;
            }
            var processes=await env.GetProcessExtendedInfosAsync();
            if(closing || request.IsCancellationRequested || webReads.Count!=0 || loggingIn || collectingReceipts)return;
            ReleaseWebPages(processes.Where(p=>p.AssociatedFrameInfos.Count==0 &&
                p.ProcessInfo.Kind==CoreWebView2ProcessKind.Renderer).Select(p=>p.ProcessInfo));
#if DEBUG
            webIdleTrims++;
#endif
        }
        catch(Exception e) when(e is OperationCanceledException || ViewUnavailable(e)) { }
        finally
        {
            if(webCleanup==request)webCleanup=null;
            request.Dispose();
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
