using System.Collections.Generic;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using static Deck.Rules;

namespace Deck;

internal partial class Shell
{
    static bool ConfirmWebChange(Window dialog)
    {
#if DEBUG
        if(Option("--smoke")){switchAsked=true;return false;}
#endif
        return MessageBox.Show(dialog,"登录的账户或站点已变化。继续将解除原倍率关联并保留报价。确认更换？",
            "更换网页账户",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    }
    async Task<LoginResult> WebLogin(string provider,string address,Action<string> progress)
    {
        var site=Ledger.Site("sub2api 账户",address);
        var (prior,balance,currency)=await Task.Run(()=>(ledger.WebAccount(provider),ledger.Remote(provider),ledger.ProviderCurrency(provider)),ending.Token);
        ending.Token.ThrowIfCancellationRequested();
        Require(balance==null || balance.Kind=="sub2api" && balance.Address==site,"请使用同一 sub2api 余额站点");
        var id=Guid.NewGuid().ToString("N");

        var (dialog,browser,read,retry,abort,status)=LoginControls(site);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ending.Token);
        using var onExit=ending.Token.Register(()=>Dispatcher.InvokeAsync(()=>{if(dialog.IsVisible)dialog.Close();}));
        loginWindow=dialog;
        var saved=false;
        LoginResult outcome=Cancelled;
        var loaded=false;
        var epoch=0;
        ulong navigation=0;
        CancellationTokenSource? checking=null;
        void ShowStage(string text){status.Text=text;progress(text);}
        void Failed(LoginResult failure){outcome=failure;ShowStage(failure.Message);}
        void Reset()
        {
            outcome=Cancelled;
            ++epoch;read.IsEnabled=false;
            checking?.Cancel();
            checking=null;
            abort.Visibility=Visibility.Collapsed;
            retry.IsEnabled=true;
        }
        async Task WaitNotice(int version,string message)
        {
            try{await Task.Delay(12000,stop.Token);}
            catch(OperationCanceledException){return;}
            if(epoch==version && !loaded && !stop.IsCancellationRequested)ShowStage(message);
        }
        async Task Probe(CoreWebView2 web)
        {
            Reset();
            if(!loaded)return;
            if(!LoginRouteReady(site,web.Source)){ShowStage("请在网页完成登录和人工验证，等待站点跳转。");return;}
            ShowStage("正在等待站点客户端就绪…");
            var version=epoch;
            try
            {
                var mark="deckReady"+Guid.NewGuid().ToString("N");
                var script=$$"""
                    (()=>{
                      if(location.origin!=={{JsonSerializer.Serialize(site)}}||document.readyState==='loading')return false;
                      const entry=Array.from(document.scripts).find(s=>s.type==='module'&&s.src&&new URL(s.src).origin===location.origin);
                      if(!entry)return false;
                      import(entry.src).then(m=>{
                        window.{{mark}}=Object.values(m).filter(c=>typeof c?.get==='function'&&
                          typeof c.defaults?.baseURL==='string'&&new URL(c.defaults.baseURL,location.href).href.replace(/\/$/,'')===location.origin+'/api/v1').length===1
                      }).catch(()=>{window.{{mark}}=false});
                      return true
                    })()
                    """;
                var started=false;
                for(int n=0;n<80 && version==epoch;n++)
                {
                    if(!started)started=await web.ExecuteScriptAsync(script).WaitAsync(stop.Token)=="true";
                    if(version!=epoch)return;
                    var result=started?await web.ExecuteScriptAsync($"window.{mark}").WaitAsync(stop.Token):"null";
                    if(version!=epoch)return;
                    if(result=="true" && LoginRouteReady(site,web.Source))
                    {
                        ShowStage("页面就绪，点击「登录后连接」核对账户和分组权限。");
                        read.IsEnabled=true;
                        return;
                    }
                    if(result=="false")break;
                    await Task.Delay(150,stop.Token);
                }
                if(version==epoch)Failed(new("unsupported","站点客户端未就绪或不兼容，请重新加载或使用账户访问令牌。"));
            }
            catch(Exception){if(version==epoch)Failed(new("network","站点加载失败，请重新加载。"));}
        }
        void Navigate()
        {
            loaded=false;Reset();
            ShowStage("正在加载登录页…");
            try{browser.CoreWebView2!.Navigate(site+"/login?redirect=%2Fkey-usage");}
            catch(Exception){Failed(new("network","网页加载失败，请检查网络后重新加载。"));}
        }
        dialog.Closed+=(_,_)=>{++epoch;stop.Cancel();};
        async Task Initialize()
        {
            outcome=Cancelled;
            ShowStage("正在初始化独立登录窗口…");
            retry.IsEnabled=false;
            _=WaitNotice(++epoch,"初始化耗时较长，请检查 WebView2 运行时。可关闭窗口后重试。");
            try
            {
                var env=await environment.Value.WaitAsync(stop.Token);
                await browser.EnsureCoreWebView2Async(env,WebOptions(env,id)).WaitAsync(stop.Token);
                if(stop.IsCancellationRequested)return;
                var web=browser.CoreWebView2!;
                ConfigureWeb(web,site);
                web.NavigationStarting+=(_,e)=>{
                    if(e.Cancel || stop.IsCancellationRequested)return;
                    navigation=e.NavigationId;loaded=false;Reset();
                    ShowStage("正在加载站点…");
                    _=WaitNotice(epoch,"站点响应较慢，请检查网络或重新加载。");
                };
                web.SourceChanged+=(_,_)=>{if(loaded && !stop.IsCancellationRequested)_=Probe(web);};
                web.NavigationCompleted+=(_,e)=>{
                    if(e.NavigationId!=navigation || stop.IsCancellationRequested)return;
                    Reset();
                    if(!e.IsSuccess || e.HttpStatusCode>=400 || !SubKeys.SameOrigin(site,web.Source))
                    {Failed(new("network","网页加载失败，请检查网络后重新加载。"));return;}
                    loaded=true;
                    _=Probe(web);
                };
                Navigate();
            }
            catch(Exception)
            {
                if(!stop.IsCancellationRequested){++epoch;retry.IsEnabled=true;Failed(new("unsupported","初始化失败，请检查 WebView2 运行时后重试。"));}
            }
        }
        dialog.Loaded+=async (_,_)=>await Initialize();
        retry.Click+=async (_,_)=>{if(browser.CoreWebView2==null)await Initialize();else Navigate();};
        abort.Click+=(_,_)=>checking?.Cancel();
        read.Click+=async (_,_)=>{
            if(!read.IsEnabled || checking!=null || !loaded || !LoginRouteReady(site,browser.CoreWebView2!.Source))return;
            outcome=Cancelled;
            read.IsEnabled=false;
            using var task=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            checking=task;
            abort.Visibility=Visibility.Visible;
            var version=epoch;
            try
            {
                var owner=await VerifyLogin(browser.CoreWebView2,site,task.Token,text=>{if(version==epoch)ShowStage(text);});
                task.Token.ThrowIfCancellationRequested();
                var account=new Binding(id,provider,Ledger.WebKind,site,owner,currency);
                if(prior!=null && (prior.User!=account.User || prior.Address!=site) &&
                    !ConfirmWebChange(dialog))
                {if(version==epoch)ShowStage("已取消更换，原授权保留。可重新核对。");return;}
                task.Token.ThrowIfCancellationRequested();
                ShowStage("正在保存网页倍率授权…");
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                task.Token.ThrowIfCancellationRequested();
                try{ledger.SetWebAccount(provider,prior,account);}
                catch(InvalidDataException){throw;}
                catch(Exception){Failed(new("save","保存网页授权失败，请检查文件权限后重试。"));return;}
                saved=true;
                ShowStage("已连接网页倍率");
                dialog.Close();
            }
            catch(Exception ex) when(!saved)
            {
                if(version!=epoch)return;
                if(task.IsCancellationRequested)ShowStage("已取消核对，原授权保留。");
                else Failed(LoginFailure(ex));
            }
            finally
            {
                if(version==epoch){checking=null;read.IsEnabled=true;abort.Visibility=Visibility.Collapsed;}
            }
        };
#if DEBUG
        if(Option("--smoke"))RunLoginFixture(dialog,read,abort,retry);
#endif
        try {dialog.ShowDialog();}
        finally
        {
            try {if(!saved && browser.CoreWebView2 is {} core)core.Profile.Delete();}
            catch(Exception){QueueProfileCleanup(id,"未连接，临时档案清理待重试");}
            finally {browser.Dispose();dialog.Content=null;ScheduleWebCleanup();}
        }
        if(saved && prior!=null)QueueProfileCleanup(prior.Id);
        return saved?new("connected","已连接网页倍率，余额查询需单独授权"):outcome;
    }

    const string LoginRequired="请在远程账户中重新登录 sub2api 网页";
    static bool LoginRouteReady(string site,string url)
    {
        if(!SubKeys.SameOrigin(site,url))return false;
        var uri=new Uri(url);
        return !new[]{uri.AbsolutePath,uri.Fragment.TrimStart('#')}.Any(path=>
            path.Split('?')[0].Trim('/').Split('/').Any(segment=>segment.Equals("login",StringComparison.OrdinalIgnoreCase)));
    }
    static async Task<string> VerifyLogin(CoreWebView2 web,string site,CancellationToken cancel,Action<string> progress)
    {
        Require(LoginRouteReady(site,web.Source),"请先在网页完成登录和验证");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var ct=timeout.Token;
        var stage="核对账户";
        try
        {
            progress("正在"+stage+"…");
            var profile=await SiteGet(web,site,"/auth/me",ct);
            var data=profile.GetProperty("data");
            var id=data.GetProperty("id").GetInt64();
            Require(id>0 && (!data.TryGetProperty("status",out var state) || state.GetString()=="active"),LoginRequired);
            ct.ThrowIfCancellationRequested();
            stage="读取分组权限";
            progress("正在"+stage+"…");
            var (available,rates)=await ReadGroups(web,site,ct,!Option("--serial-groups"));
            await Task.Run(()=>SubKeys.ReadGroups(available,rates),ct);
            ct.ThrowIfCancellationRequested();
            return id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch(OperationCanceledException) when(!cancel.IsCancellationRequested)
        {throw new InvalidDataException(stage+"超时，请检查网络后重试");}
    }
}
