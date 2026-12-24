using System.Windows.Media;
using Forms = System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace Deck;

internal partial class Shell
{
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
    CancellationTokenSource? suspend;
    bool hiddenBalances,hiddenRefresh;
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
            Post(new {hidden=false,scan=clock.State,balances=hiddenBalances,refresh=hiddenRefresh});
            hiddenBalances=hiddenRefresh=false;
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
                await Task.Delay(attempt==0?2500:500,request.Token);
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
}
