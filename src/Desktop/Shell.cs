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
    readonly string? installed=InstalledUninstaller();
    bool CustomHome=>!Path.TrimEndingDirectorySeparator(home).Equals(DefaultHome,StringComparison.OrdinalIgnoreCase);
    Shell(string root, RemoteClient? testClient=null)
    {
        Stage("host");home = root;
        if(testClient==null)CheckLocation(root);
        environment=new(()=>CoreWebView2Environment.CreateAsync(null,Path.Combine(home,"WebProfile"),BrowserOptions()));
        if(!Environment.GetCommandLineArgs().Contains("--tray")) _=environment.Value;
        Stage("environment-request");ledger = new Ledger(root,unlock:testClient==null?Unlock:null,desktop:testClient==null);ledger.ConfigurationStamp=Sources.Locations.Stamp;Stage("ledger"); ledger.Identify=s=>Detect(s); ledger.IdentifyProvider=Detect; clock = new(TimeProvider.System, ledger.Scan,ct=>ledger.Scan(true,ct));
        CleanupPendingFiles();
        if(!CustomHome && testClient==null && ledger.Fresh)
            ledger.LocateFirstRun(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),Environment.GetEnvironmentVariable);
        Title = Trial?"Harness Token Deck · 本地试用":"Harness Token Deck"; Width = 1320; Height = 880; MinWidth = 740; MinHeight = 580;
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
            if (ledger.Settings.Tray) Hide(); else Exit(userExit:true);
        };
        client=testClient??new RemoteClient(remoteHttp,Unlock,ledger.CredentialFile,SaveGrant);
        receipts=new(ledger,TimeProvider.System,(run,ct)=>client.Deposits(run.Binding,run.Through,run.From,ct,run.Mode=="recent"?1:10));
        receipts.Changed+=()=>Dispatcher.InvokeAsync(()=>
        {
            if(hidden)hiddenBalances=true;
            else Post(new {balances=true});
        });
        receipts.Start();
        TimeProvider pollTime=TimeProvider.System;
#if DEBUG
        if(Option("--smoke"))pollTime=simulatedPoll;
#endif
        balances=new(ledger,pollTime,client.Query);
        balances.Warning+=warning=>Dispatcher.InvokeAsync(()=>
        {
            if(closing)return;
            var action=warning.NeedsLogin?"请打开钱包重新登录":"请检查网络或手动重试同步";
            if(hidden || view?.CoreWebView2==null || !IsVisible)
                tray.ShowBalloonTip(8000,warning.Name+" · 余额同步失败",warning.Reason+"。"+action,Forms.ToolTipIcon.Warning);
            else Post(new {balanceWarning=warning});
        });
        tray.BalloonTipClicked+=(_,_)=>OpenWindow();
        balances.Changed+=()=>Dispatcher.InvokeAsync(()=>{
            if(hidden)hiddenBalances=true;
            else Post(new {balances=true});
        });
        factors=new(ledger,TimeProvider.System,ReadRatio);
        factors.Changed+=(provider,group)=>Dispatcher.InvokeAsync(()=>{
            if(hidden)hiddenRefresh=true;
            else Post(new {factor=new {provider,group}});
        });
        factors.Start();
        ledger.AccountStarted+=provider=>_=balances.Refresh(provider,manual:false);
        ledger.SessionStarted+=(provider,group)=>_=factors.Check(provider,group);
        balances.Start();
        ledger.AuthorizationExpired+=account=>
        {
            if(account.KeyGroup==null)ReleaseGrant(account.Id);
            if(account.LoginProfile is {} profile)Dispatcher.InvokeAsync(()=>{_=QueueProfileCleanup(profile,login:true);});
            Dispatcher.InvokeAsync(()=>
            {
                if(closing)return;
                if(hidden)hiddenRefresh=true;
                else Post(new {refresh=true,authorizationExpired=true});
            });
        };
        ledger.Published+=publication=>Dispatcher.InvokeAsync(()=>{if(!hidden)Post(new {publication});});
        ledger.Committed += () => Dispatcher.InvokeAsync(() => { if (!hidden) Post(new { committed = true }); });
        clock.Changed += state => Dispatcher.InvokeAsync(() => { if (!hidden) Post(new { scan = state }); });
        clock.Request(false);
        ScheduleCloud(true);
    }
    async void Exit(int code = 0,bool userExit=false)
    {
        if (closing || exitRequested) return;
        exitRequested=true;
        if(userExit && !await SyncBeforeExit()){exitRequested=false;return;}
        closing = true; ending.Cancel(); tray.Visible = false;
        if(view!=null) RememberWindow();
        await StopCloud();
        await clock.DisposeAsync(); await balances.DisposeAsync(); await receipts.DisposeAsync(); await factors.DisposeAsync(); remoteHttp.Dispose();
        try { await Task.WhenAll(jobs.ToArray()); } catch (Exception) { /* Bridge reports individual errors. */ }
        microsoft?.Dispose();
        ExpireGrants(true);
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
}
