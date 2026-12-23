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
        Sample("ready");
        await Task.Delay(1000); Sample("first");
        await Task.Delay(4000); Sample("idle5");
        await Task.Delay(9000); Sample("idle14");
        if(!painted && !Option("--no-startup-trim"))throw new Exception("missing first-paint notification");
        Hide();
        await Task.Delay(1500); Sample("hidden");
        await Task.Delay(10500); Sample("tray");
        OpenWindow();
        await Task.Delay(1200);
        await Check("!!document.querySelector('.monitor') && !document.querySelector('.alert')");
        if(web.BrowserProcessId!=browser || web.IsSuspended)throw new Exception("memory run lost main browser");
        Sample("restore");
        await Task.Delay(4300); Sample("restored");
    }
}
#endif
