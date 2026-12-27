using System.Windows.Media;
using Forms = System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace Deck;

internal partial class Shell
{
    static string DataRoot=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"HarnessDeck.Local");
#if DECK_INSTALLED
    static bool Trial=>false;
#else
    static bool Trial=>true;
#endif
    static string DefaultHome=>Path.Combine(DataRoot,Trial?"trial":"v2");
    static void CheckLocation(string path)=>Ledger.CheckDesktopLocation(path,Path.Combine(DataRoot,"v1"),
        Environment.GetEnvironmentVariable("OneDriveConsumer")??Environment.GetEnvironmentVariable("OneDrive"),Path.Combine(DataRoot,Trial?"v2":"trial"));
    static string? InstalledUninstaller()
    {
        var file=Path.Combine(AppContext.BaseDirectory,"Uninstall.exe");
        var manifest=Path.Combine(AppContext.BaseDirectory,"app","installed.txt");
        if(!File.Exists(file)||!File.Exists(manifest))return null;
        try
        {
            if(File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))return null;
            var entries=File.ReadAllLines(manifest);
            return entries.Contains("Harness Token Deck.exe") && entries.Contains(@"app\deck-v2.txt") && entries.Contains(@"app\ui\index.html")?file:null;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return null;}
    }
    const string Origin = "https://deck.invalid/";
    static string StartupName=>Trial?"HarnessDeck.Local.Trial":"HarnessDeck.Local.V2";
    static readonly System.Collections.Generic.List<string> stages=[];
    static void Stage(string name)
    {
        if(!Environment.GetCommandLineArgs().Contains("--verify-start"))return;
        using var process=System.Diagnostics.Process.GetCurrentProcess();
        stages.Add($"{name} {(DateTime.Now-process.StartTime).TotalMilliseconds:0}");
    }
#if DECK_BUNDLE
    static string Assets=>Path.Combine(AppContext.BaseDirectory,"app");
#else
    static string Assets=>AppContext.BaseDirectory;
#endif

    [STAThread]
    static int Main(string[] args)
    {
        Stage("main");
        if(!Option("--system-wpf"))
            RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var baseDir = DefaultHome;
        var index = Array.IndexOf(args, "--data");
        try
        {
            Rules.Require(index<0 || index+1<args.Length && !string.IsNullOrWhiteSpace(args[index+1]) &&
                !args[index+1].StartsWith("--",StringComparison.Ordinal),"请在 --data 后指定独立的本机数据目录");
            var root=index>=0?Path.GetFullPath(args[index+1]):baseDir;
#if DEBUG
            if (args.Contains("--smoke")) { root = Path.Combine(Path.GetFullPath(".verify"), "window-" + Guid.NewGuid().ToString("N")); Seed(root); if(!Option("--sync"))SeedLegacyReview(root); }
#endif
            if (args.Contains("--verify-start"))
            {
                if(args.Contains("--verify-trial") && (!Trial || baseDir!=Path.Combine(DataRoot,"trial") || InstalledUninstaller()!=null))return 5;
                if(args.Contains("--verify-installed") && (Trial || baseDir!=Path.Combine(DataRoot,"v2")))return 5;
                root=Path.Combine(Path.GetFullPath(".verify"),"launch-"+Guid.NewGuid().ToString("N"));
                var check=new Shell(root); app.MainWindow=check;
                check.VerifyLaunch();
                return app.Run();
            }
#if DEBUG
            var window = args.Contains("--smoke") ? new Shell(root,FixtureClient()) : new Shell(root);
#else
            var window = new Shell(root);
#endif
            app.MainWindow = window;
#if DEBUG
            if (args.Contains("--smoke")) { window.Smoke(args.Contains("--long")); return app.Run(); }
#endif
            if (!args.Contains("--tray")) window.OpenWindow();
            return app.Run();
        }
        catch (Exception error)
        {
            if (!args.Contains("--smoke") && !args.Contains("--verify-start"))
            {
                var reason=error switch
                {
                    InvalidDataException e=>e.Message,
                    UnauthorizedAccessException=>"账本目录没有读写权限。",
                    Microsoft.Data.Sqlite.SqliteException e=>$"数据库打开或升级失败（SQLite {e.SqliteExtendedErrorCode}）。请保留原账本和升级前副本。",
                    IOException=>"无法读写账本或创建升级前副本，请检查目录权限和剩余空间。",
                    _=>"程序初始化失败，请检查程序文件和运行环境。"
                };
                MessageBox.Show("启动失败。"+reason, "Harness Token Deck");
            }
            return 1;
        }
    }
    void Startup(bool on)
    {
        using var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        var command = $"\"{Environment.ProcessPath}\" --tray --data \"{home}\"";
        var existing = run.GetValue(StartupName);
        if (!on)
        {
            if (string.Equals(existing as string,command,StringComparison.OrdinalIgnoreCase))
                run.DeleteValue(StartupName, false);
            return;
        }
        Rules.Require(existing == null || string.Equals(existing as string,command,StringComparison.OrdinalIgnoreCase), "另一实例已启用登录启动");
        run.SetValue(StartupName, command);
    }
}
