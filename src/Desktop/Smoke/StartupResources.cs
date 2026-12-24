#if DEBUG
using System.Diagnostics;
using System.Runtime.InteropServices;
namespace Deck;

internal partial class Shell
{
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryCounters
    {
        public uint Size, PageFaults;
        public nuint PeakWorkingSet, WorkingSet, PeakPaged, Paged, PeakNonPaged, NonPaged;
        public nuint PageFile, PeakPageFile, PrivateBytes, PrivateWorkingSet;
        public ulong SharedCommit;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool K32GetProcessMemoryInfo(IntPtr process,out MemoryCounters counters,uint size);

    async Task StartupResources()
    {
        var output=Path.Combine(home,"startup.tsv");
        File.WriteAllText(output,"phase\tms\tpainted\thostWS\thostPrivateWS\thostCommit\twebWS\twebPrivateWS\twebCommit\tmanagedHeap\n");
        using var host=Process.GetCurrentProcess();
        var browser=web.BrowserProcessId;
        var start=host.StartTime;
        var size=(uint)Marshal.SizeOf<MemoryCounters>();
        MemoryCounters Read(Process process)
        {
            if(!K32GetProcessMemoryInfo(process.Handle,out var info,size))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            return info;
        }
        void Sample(string phase)
        {
            var main=Read(host);
            nuint ws=0,resident=0,commit=0;
            foreach(var child in web.Environment.GetProcessInfos())
            {
                try
                {
                    using var process=Process.GetProcessById(child.ProcessId);
                    var info=Read(process);
                    ws+=info.WorkingSet;
                    resident+=info.PrivateWorkingSet;
                    commit+=info.PrivateBytes;
                }
                catch(ArgumentException) { } // Process already exited.
            }
            File.AppendAllText(output,string.Join('\t',phase,(DateTime.Now-start).TotalMilliseconds.ToString("F0"),painted,
                main.WorkingSet,main.PrivateWorkingSet,main.PrivateBytes,ws,resident,commit,GC.GetTotalMemory(false))+"\n");
        }
        async Task Restore(string phase)
        {
            // Check a committed change, not just the chart DOM retained while hidden.
            var before=ledger.Get("Claude Code").Revision;
            File.AppendAllText(Path.Combine(home+"-source","usage.jsonl"),JsonSerializer.Serialize(new
            {
                type="assistant",sessionId="local",timestamp=DateTimeOffset.UtcNow.ToString("O"),
                message=new {id="restore-"+phase,model="claude-test",usage=new {input_tokens=60000,cache_read_input_tokens=0,output_tokens=123}}
            })+"\n");
            for(int attempt=0;attempt<2;attempt++)
            {
                clock.Request();
                await clock.Completion;
                if(ledger.Get("Claude Code").Revision>before)break;
                await Task.Delay(1050); // A scheduled scan may have just frozen its file boundary.
            }
            if(ledger.Get("Claude Code").Revision<=before)throw new Exception("hidden scan did not commit");
            fullReads=usageReads=monitors=0;
            web.WebMessageReceived+=CountRequests;
            try
            {
                var elapsed=Stopwatch.StartNew();
                var minute=ledger.Now/60000;
                OpenWindow();
                var paintedChart=web.ExecuteScriptAsync("""
                    (()=>{window.deckRestored=false;
                    const frame=()=>{
                      if(document.querySelector('.monitor .chart')?.getBoundingClientRect().width>0)
                        requestAnimationFrame(()=>{window.deckRestored=true});
                      else requestAnimationFrame(frame);
                    };
                    requestAnimationFrame(frame);
                    })()
                    """);
                await paintedChart.WaitAsync(TimeSpan.FromSeconds(5));
                while(await web.ExecuteScriptAsync("window.deckRestored").WaitAsync(TimeSpan.FromSeconds(5))!="true")
                {
                    if(elapsed.ElapsedMilliseconds>=5000)throw new Exception("restored chart did not paint");
                    await Task.Delay(20);
                }
                var firstFrame=elapsed.ElapsedMilliseconds;
                while(await web.ExecuteScriptAsync("window.deckUpdated").WaitAsync(TimeSpan.FromSeconds(5))!="true")
                {
                    if(elapsed.ElapsedMilliseconds>=5000)throw new Exception("restored ledger stayed stale");
                    await Task.Delay(10);
                }
                var updated=elapsed.ElapsedMilliseconds;
                await Task.Delay(500);
                File.AppendAllText(Path.Combine(home,"resources.txt"),
                    $"{phase}: chart painted in {firstFrame} ms, updated totals and session in {updated} ms, full={fullReads}, usage={usageReads}, monitor={monitors}\n");
                if(fullReads!=0 || minute==ledger.Now/60000 && (usageReads!=1 || monitors!=1))
                    throw new Exception("restore should read each visible result once");
                if(web.BrowserProcessId!=browser || web.IsSuspended || hidden || hiddenCleaned)
                    throw new Exception("memory run lost main browser or failed to resume");
                await Check("!!document.querySelector('.monitor') && !document.querySelector('.alert')");
            }
            finally{web.WebMessageReceived-=CountRequests;}
        }
        Task WatchUpdate()=>web.ExecuteScriptAsync("""
            (()=>{
                const total=()=>document.querySelector('.metric:nth-child(5) strong')?.title;
                const session=()=>document.querySelector('.trigger span[title*="Token"]')?.title;
                const prior=total(), previous=session();
                window.deckUpdated=false;
                const observer=new MutationObserver(()=>{
                    if(total() && total()!==prior && session() && session()!==previous) {
                        observer.disconnect();
                        requestAnimationFrame(()=>requestAnimationFrame(()=>window.deckUpdated=true));
                    }
                });
                observer.observe(document.querySelector('main'),{attributes:true,childList:true,subtree:true});
            })()
            """);
        bool enabled=!Option("--no-startup-trim");
        async Task WaitForTrim(int count)
        {
            for(int i=0;enabled && !hiddenCleaned && i<50;i++)await Task.Delay(100);
            if(!web.IsSuspended || hiddenCleaned!=enabled || hiddenTrims!=(enabled?count:0))
                throw new Exception($"unexpected hidden cleanup: {hiddenTrims}, suspended={web.IsSuspended}");
        }
        Sample("ready");
        if(Option("--early-memory"))
        {
            await Task.Delay(1000); Sample("first");
            await WatchUpdate();
            WindowState=WindowState.Minimized;
            await Task.Delay(11500);
            await WaitForTrim(1);
            Sample("early-minimized");
            await Restore("early-minimized");
            await Task.Delay(5000); Sample("restored");
            if(windowCleanup!=null || startupHostDone!=enabled || startupWebDone!=enabled)
                throw new Exception("early minimize did not cover startup cleanup");
            return;
        }
        // Hide before the paint notification, then return inside the hot-restore window.
        await WatchUpdate();
        WindowState=WindowState.Minimized;
        await Task.Delay(600); Sample("hot");
        if(web.IsSuspended || hiddenTrims!=0)throw new Exception("hot restore reclaimed too early");
        await Restore("hot");
        await Task.Delay(6000); Sample("idle");
        if(!painted || startupHostDone!=enabled || startupWebDone!=enabled)
            throw new Exception("deferred first-paint cleanup");

        var account=new Binding(Guid.NewGuid().ToString("N"),"demo",Ledger.WebKind,"https://keys.invalid","81","USD");
        ledger.SetWebAccount("demo",null,account);
        await WebPricesFor(account,ending.Token,22);
        await Task.Delay(2800); Sample("visible-rate");
        if(webReads.Count!=0 || webGroupTrims!=0 || webIdleTrims!=(enabled?1:0))
            throw new Exception("visible rate lookup must leave the main renderer alone");
        await WatchUpdate();
        Hide();
        await Task.Delay(1500); Sample("hidden");
        // Keep a tracked operation active over the ten-second threshold.
        var pending=new TaskCompletionSource();
        jobs.Add(pending.Task);
        try
        {
            await Task.Delay(9200); Sample("busy");
            if(!web.IsSuspended || hiddenTrims!=0)throw new Exception("trim ran during active work");
        }
        finally{pending.SetResult();jobs.Remove(pending.Task);}
        await WaitForTrim(1);
        await Task.Delay(1500);
        Sample("tray");
        await WebPricesFor(account,ending.Token,22);
        await Task.Delay(2800); Sample("hidden-rate");
        if(webReads.Count!=0 || webGroupTrims!=(enabled?1:0) || hiddenTrims!=(enabled?1:0))
            throw new Exception("suspended rate lookup cleanup");
        await Restore("tray");
        Sample("restore");
        await WatchUpdate();
        WindowState=WindowState.Minimized;
        await Task.Delay(11500);
        await WaitForTrim(2);
        Sample("minimized");
        await Restore("minimized");
        await Task.Delay(3500); Sample("restored");
    }
}
#endif
