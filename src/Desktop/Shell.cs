global using System;
global using System.IO;
global using System.Linq;
global using System.Threading;
global using System.Threading.Tasks;
global using System.Text.Json;
global using System.Windows;
using System.Windows.Media;
using Forms = System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace Deck;

internal partial class Shell : Window
{
    readonly string home;
    readonly Ledger ledger;
    readonly ScanClock clock;
    readonly Forms.NotifyIcon tray;
    readonly CancellationTokenSource ending = new();
    WebView2? view;
    readonly Lazy<Task<CoreWebView2Environment>> environment;
    bool closing, hidden;
    string? relocation,uninstaller;
    static string DefaultHome=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"HarnessDeck.Local","v1");
    static string? InstalledUninstaller()
    {
        var file=Path.Combine(AppContext.BaseDirectory,"Uninstall.exe");
        var manifest=Path.Combine(AppContext.BaseDirectory,"app","installed.txt");
        if(!File.Exists(file)||!File.Exists(manifest))return null;
        try
        {
            if(File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))return null;
            var entries=File.ReadAllLines(manifest);
            return entries.Contains("Harness Token Deck.exe") && entries.Contains(@"app\ui\index.html")?file:null;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return null;}
    }
    readonly string? installed=InstalledUninstaller();
    bool CustomHome=>!Path.TrimEndingDirectorySeparator(home).Equals(DefaultHome,StringComparison.OrdinalIgnoreCase);
    const string Origin = "https://deck.invalid/";
    const string StartupName = "HarnessDeck.Local.V1";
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
        var root = index >= 0 && index + 1 < args.Length ? Path.GetFullPath(args[index + 1]) : baseDir;
        try
        {
#if DEBUG
            if (args.Contains("--smoke")) { root = Path.Combine(Path.GetFullPath(".verify"), "window-" + Guid.NewGuid().ToString("N")); Seed(root); SeedLegacyReview(root); }
#endif
            if (args.Contains("--verify-start"))
            {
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
    record Placement(double X,double Y,double Width,double Height);
    void PlaceWindow()
    {
        try
        {
            var path=Path.Combine(home,"window.json");
            if(!File.Exists(path) || JsonSerializer.Deserialize<Placement>(File.ReadAllText(path)) is not Placement pos) return;
            var area=SystemParameters.WorkArea;
            Width=Math.Clamp(pos.Width,MinWidth,Math.Max(MinWidth,area.Width));
            Height=Math.Clamp(pos.Height,MinHeight,Math.Max(MinHeight,area.Height));
            if(Forms.Screen.AllScreens.Any(s=>s.WorkingArea.Contains((int)pos.X+40,(int)pos.Y+20)))
            {
                WindowStartupLocation=WindowStartupLocation.Manual;Left=pos.X;Top=pos.Y;
            }
        }
        catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException) { }
    }
    void RememberWindow()
    {
        var bounds=RestoreBounds;
        if(!ShowInTaskbar || bounds.IsEmpty || !double.IsFinite(bounds.X+bounds.Y+bounds.Width+bounds.Height)) return;
        try
        {
            var path=Path.Combine(home,"window.json");
            File.WriteAllText(path+".tmp",JsonSerializer.Serialize(new Placement(bounds.X,bounds.Y,bounds.Width,bounds.Height)));
            File.Move(path+".tmp",path,true);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
    }
    Shell(string root, RemoteClient? testClient=null)
    {
        Stage("host");home = root;
        environment=new(()=>CoreWebView2Environment.CreateAsync(null,Path.Combine(home,"WebProfile"),BrowserOptions()));
        if(!Environment.GetCommandLineArgs().Contains("--tray")) _=environment.Value;
        Stage("environment-request");ledger = new Ledger(root,unlock:testClient==null?Unlock:null);ledger.ConfigurationStamp=Sources.Locations.Stamp;Stage("ledger"); ledger.Identify=s=>Detect(s); ledger.IdentifyProvider=Detect; clock = new(TimeProvider.System, ledger.Scan,ct=>ledger.Scan(true,ct));
        if(!CustomHome && testClient==null && ledger.Fresh)
            ledger.LocateFirstRun(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),Environment.GetEnvironmentVariable);
        Title = "Harness Token Deck"; Width = 1320; Height = 880; MinWidth = 740; MinHeight = 580;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        PlaceWindow();
        Background = new SolidColorBrush(ledger.Settings.Dark ? Color.FromRgb(11,9,8) : Color.FromRgb(245,247,251));
        ledger.InitializeTray();
        var iconUri=new Uri("pack://application:,,,/Deck.ico");
        Icon=System.Windows.Media.Imaging.BitmapFrame.Create(iconUri);
        using var stream=Application.GetResourceStream(iconUri).Stream;
        tray = new Forms.NotifyIcon { Text = Title, Icon = new System.Drawing.Icon(stream,Forms.SystemInformation.SmallIconSize), Visible = true, ContextMenuStrip = new() };
        tray.DoubleClick += (_, _) => OpenWindow();
        tray.ContextMenuStrip.Opening += (_, e) => { Menu(); e.Cancel=false; };
        StateChanged += (_, _) => VisibilityChanged();
        IsVisibleChanged += (_, _) => VisibilityChanged();
        Closing += (_, e) =>
        {
            if (closing) return;
            e.Cancel = true;
            if (ledger.Settings.Tray) Hide(); else Exit();
        };
        client=testClient??new RemoteClient(remoteHttp,Unlock,ledger.CredentialFile,SaveGrant);
        balances=new(ledger,TimeProvider.System,client.Query);
        balances.Changed+=()=>Dispatcher.InvokeAsync(()=>{if(!hidden) Post(new { balances=true });});
        factors=new(ledger,TimeProvider.System,ReadRatio);
        factors.Changed+=(provider,group)=>Dispatcher.InvokeAsync(()=>{if(!hidden) Post(new { factor=new {provider,group} });});
        factors.Start();
        ledger.AccountStarted+=provider=>_=balances.Refresh(provider);
        ledger.SessionStarted+=(provider,group)=>_=factors.Check(provider,group);
        balances.Start();
        ledger.AuthorizationExpired+=()=>Dispatcher.InvokeAsync(()=>{if(!hidden)Post(new {refresh=true});});
        ledger.Published+=publication=>Dispatcher.InvokeAsync(()=>{if(!hidden)Post(new {publication});});
        ledger.Committed += () => Dispatcher.InvokeAsync(() => { if (!hidden) Post(new { committed = true }); });
        clock.Changed += state => Dispatcher.InvokeAsync(() => { if (!hidden) Post(new { scan = state }); });
        clock.Request(false);
    }
    void Menu()
    {
        var items = tray.ContextMenuStrip!.Items;
        while (items.Count > 0) { var item = items[0]; items.RemoveAt(0); item.Dispose(); }
        items.Add("打开窗口", null, (_, _) => OpenWindow());
        items.Add("立即更新本地", null, (_, _) => clock.Request());
        var lines=ledger.ActiveBalances();
        if(lines.Length>0)items.Add(new Forms.ToolStripSeparator());
        foreach (var line in lines)items.Add(line.Replace("&","&&")).Enabled=false;
        items.Add(new Forms.ToolStripSeparator()); items.Add("退出", null, (_, _) => Exit());
    }
    async void Exit(int code = 0)
    {
        if (closing) return;
        closing = true; firstWindow.Cancel(); ending.Cancel(); tray.Visible = false;
        if(view!=null) RememberWindow();
        await clock.DisposeAsync(); await balances.DisposeAsync(); await factors.DisposeAsync(); remoteHttp.Dispose();
        try { await Task.WhenAll(jobs.ToArray()); } catch (Exception) { /* Bridge reports individual errors. */ }
        view?.Dispose(); tray.ContextMenuStrip?.Dispose(); tray.Icon?.Dispose(); tray.Dispose();
        try { await Task.Run(ledger.Flush); }
        catch { code=2; MessageBox.Show("账本收尾未完成，已提交的分支将在下次启动时继续结算。",Title); }
        if(relocation!=null)
        {
            try { await Task.Run(()=>ledger.RelocateOnExit(relocation)); }
            catch(Exception ex)
            {
                MessageBox.Show(ex is InvalidDataException?ex.Message:"数据库迁移未完成，已保留原库。请检查目标空间和读写权限。",Title);
                code=2;
            }
        }
        ledger.Dispose();
        if(uninstaller!=null && code==0)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uninstaller,CustomHome?"/KEEPDATA":"")
                    {UseShellExecute=true,WorkingDirectory=AppContext.BaseDirectory})?.Dispose();
            }
            catch(Exception)
            {
                MessageBox.Show($"无法打开卸载向导。请直接运行 {uninstaller}",Title);
                code=2;
            }
        }
        Application.Current.Shutdown(code);
    }
    CancellationTokenSource? suspend;
    void VisibilityChanged(bool initialized=false)
    {
        bool next=!IsVisible || WindowState==WindowState.Minimized;
        if(closing || !initialized && next==hidden)return;
        hidden=next;
        UpdateHostIdle();
        if(hidden)firstWindow.Cancel();
        suspend?.Cancel();
        if(view?.CoreWebView2 is not {} core)return;
        if(hidden)
        {
            CancelQueries();
            priceRequest?.Cancel();
            Post(new {hidden=true});
            view.Visibility=Visibility.Hidden;
            suspend=CancellationTokenSource.CreateLinkedTokenSource(ending.Token);
            _=SuspendAsync(core,suspend);
        }
        else
        {
            ResumeView(core);
            view.Visibility=Visibility.Visible;
            Post(new {hidden=false,scan=clock.State});
        }
    }
    static bool ViewUnavailable(Exception e) => e is InvalidOperationException or NotImplementedException or System.Runtime.InteropServices.COMException;
    static void ResumeView(CoreWebView2 core)
    {
        try { core.Resume(); }
        catch(Exception e) when(ViewUnavailable(e)) { }
    }
    async Task SuspendAsync(CoreWebView2 core,CancellationTokenSource request)
    {
        try
        {
            for(int attempt=0;attempt<3;attempt++)
            {
                await Task.Delay(500,request.Token);
                if(!hidden || closing || suspend!=request)return;
                bool done=false;
                try { done=await core.TrySuspendAsync(); }
                catch(Exception e) when(ViewUnavailable(e)) { }
                // Resume can run during TrySuspendAsync, before the runtime finishes hiding.
                if(!closing && !hidden)ResumeView(core);
#if DEBUG
                if(Option("--smoke") && Option("--long"))
                    File.AppendAllText(Path.Combine(home,"resources.txt"),$"suspend attempt {attempt+1}, hidden={hidden}, result={done}, suspended={core.IsSuspended}\n");
#endif
                if(done || request.IsCancellationRequested)return;
            }
        }
        catch(OperationCanceledException) when(request.IsCancellationRequested) { }
        finally
        {
            if(suspend==request)suspend=null;
            request.Dispose();
        }
    }
    async void OpenWindow()
    {
        if (closing) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Stage("show");Show(); Activate();
        if (view != null) return;
        view = new WebView2(); Content = view;
        try
        {
            Stage("shown");var env = await environment.Value;Stage("environment");
            if (closing) return;
            await view.EnsureCoreWebView2Async(env);
            if (closing) return;
            Stage("webview");var web = view.CoreWebView2;
            web.Settings.AreDefaultContextMenusEnabled = false; web.Settings.AreDevToolsEnabled = false;
            web.Settings.AreBrowserAcceleratorKeysEnabled = false; web.Settings.AreHostObjectsAllowed = false;
            web.SetVirtualHostNameToFolderMapping("deck.invalid", Path.Combine(Assets, "ui"), CoreWebView2HostResourceAccessKind.DenyCors);
            web.NavigationStarting += (_, e) => e.Cancel = e.Uri != Origin + "index.html";
            web.NewWindowRequested += (_, e) => e.Handled = true;
            web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            web.WebMessageReceived += Receive;
            web.NavigationCompleted+=(_,_)=>{if(hidden)Post(new {hidden=true});};
            if(Environment.GetCommandLineArgs().Contains("--verify-start"))
                web.NavigationCompleted+=(_,_)=>Stage("loaded");
            Stage("navigate");web.Navigate(Origin + "index.html");
            if(hidden)VisibilityChanged(true);
        }
        catch (Exception) { if (!closing) Content = new System.Windows.Controls.TextBlock { Text = "无法启动 WebView2，请检查运行时。", Margin = new Thickness(32) }; }
    }
    void Post(object message)
    {
        if (!closing && view?.CoreWebView2 is { } web) web.PostWebMessageAsJson(JsonSerializer.Serialize(message, Wire));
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
