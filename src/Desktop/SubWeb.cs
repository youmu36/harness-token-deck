using System.Collections.Generic;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using static Deck.Rules;

namespace Deck;
internal partial class Shell
{
    // Never use the main view or an external browser profile. The site's own page handles
    // authentication and renewal. No host objects, login response, cookies or tokens cross over.
    static CoreWebView2ControllerOptions WebOptions(CoreWebView2Environment env,string id)
    {
        Require(Guid.TryParseExact(id,"N",out _));
        var options=env.CreateCoreWebView2ControllerOptions();
        options.ProfileName="sub-"+id;
        return options;
    }
    void ConfigureWeb(CoreWebView2 web,string site)
    {
        web.Settings.AreHostObjectsAllowed=false;
        web.Settings.IsWebMessageEnabled=false;
        web.Settings.AreDevToolsEnabled=false;
        web.Settings.AreDefaultContextMenusEnabled=false;
        web.Settings.AreBrowserAcceleratorKeysEnabled=false;
        web.Settings.IsPasswordAutosaveEnabled=false;
        web.Settings.IsGeneralAutofillEnabled=false;
        web.NavigationStarting+=(_,e)=>e.Cancel=!SubKeys.SameOrigin(site,e.Uri);
        web.NewWindowRequested+=(_,e)=>e.Handled=true;
        web.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
        web.DownloadStarting+=(_,e)=>e.Cancel=true;
#if DEBUG
        if(Option("--smoke"))MockKeysPage(web,site);
#endif
    }
    async Task<CoreWebView2Controller> HiddenWeb(string id)
    {
        var env=await environment.Value;
        var parent=new WindowInteropHelper(this).EnsureHandle();
        var controller=await env.CreateCoreWebView2ControllerAsync(parent,WebOptions(env,id));
        controller.IsVisible=false;
        controller.Bounds=new System.Drawing.Rectangle(0,0,1,1);
        return controller;
    }
    async Task ForgetProfile(string id)
    {
        var controller=await HiddenWeb(id);
        try {controller.CoreWebView2.Profile.Delete();}
        finally {controller.Close();}
    }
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
        var browser=new WebView2();
        var read=new Button {Content="登录后连接",Padding=new(15,7,15,7),IsEnabled=false};
        var status=new TextBlock {Text="请完成登录和人机验证，再点右侧按钮。跳转后无需在网页填写 API Key。连接后窗口会自动关闭。",
            TextWrapping=TextWrapping.Wrap,Margin=new(0,5,12,0)};
        var addressBar=new StackPanel();
        addressBar.Children.Add(new TextBlock {Text=site,FontWeight=FontWeights.SemiBold,FontSize=15});
        addressBar.Children.Add(status);
        var header=new DockPanel {Margin=new(14,10,14,10)};
        DockPanel.SetDock(read,Dock.Right);
        var retry=new Button{Content="重新加载",Padding=new(10,7,10,7),Margin=new(0,0,8,0),IsEnabled=false};
        var abort=new Button{Content="取消核对",Padding=new(10,7,10,7),Margin=new(0,0,8,0),Visibility=Visibility.Collapsed};
        DockPanel.SetDock(retry,Dock.Right);DockPanel.SetDock(abort,Dock.Right);
        header.Children.Add(read);header.Children.Add(retry);header.Children.Add(abort);header.Children.Add(addressBar);
        var layout=new DockPanel();
        DockPanel.SetDock(header,Dock.Top);layout.Children.Add(header);layout.Children.Add(browser);
        var dialog=new Window {Owner=this,Title="登录 sub2api · "+site,Content=layout,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=Math.Min(820,SystemParameters.WorkArea.Width),Height=Math.Min(790,SystemParameters.WorkArea.Height),MinWidth=630,MinHeight=440};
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

    readonly SemaphoreSlim webSlots=new(2);
    void QueueProfileCleanup(string id,string warning="已连接，旧档案清理待重试")
    {
        async Task Remove()
        {
            await Task.Yield();
            for(int attempt=0;attempt<2;attempt++)
            {
                try
                {
                    await webSlots.WaitAsync(ending.Token);
                    try{await ForgetProfile(id);}finally{webSlots.Release();}
                    return;
                }
                catch(Exception) when(!closing)
                {
                    if(attempt==0)await Task.Delay(1300,ending.Token);
                    else Post(new {cleanup=warning});
                }
            }
        }
        var job=Remove();jobs.Add(job);
        _=Observe();
        async Task Observe(){try{await job;}catch(Exception) when(closing){}finally{jobs.Remove(job);}}
    }

    // All concurrent requests for one profile share one temporary controller and one
    // observation of its group rates. Never let one key's failure poison another.
    sealed class WebBatch
    {
        public CoreWebView2Controller? Controller;
        public bool Slot;
        public Task<(JsonElement Available,JsonElement Rates)> Groups=null!;
        public readonly Dictionary<long,Task<WebPrices>> Reads=[];
    }
    readonly Dictionary<string,WebBatch> webReads=[];
    Task<WebPrices> WebPricesFor(Binding account,CancellationToken cancel,long? tokenId=null)
    {
        if(!Dispatcher.CheckAccess())return Dispatcher.InvokeAsync(()=>WebPricesFor(account,cancel,tokenId),
            System.Windows.Threading.DispatcherPriority.Normal,cancel).Task.Unwrap();
        cancel.ThrowIfCancellationRequested();
        Require(ledger.WebAccount(account.Provider)==account,"网页授权已更改，请重新加载");
        var key=tokenId??0;
        if(!webReads.TryGetValue(account.Id,out var batch))
        {
            batch=new();
            webReads.Add(account.Id,batch);
            batch.Groups=OpenPrices(batch,account,ending.Token);
        }
        if(!batch.Reads.TryGetValue(key,out var job))
        {
            job=ReadPrices(batch,account,tokenId,ending.Token);
            batch.Reads[key]=job;
            jobs.Add(job);
            _=Watch(job);
        }
        return job.WaitAsync(cancel);

        async Task Watch(Task<WebPrices> task)
        {
            try {await task;} catch(Exception) { /* The requesting operation reports the error. */ }
            finally
            {
                jobs.Remove(task);
                batch.Reads.Remove(key);
                if(batch.Reads.Count==0)
                {
                    webReads.Remove(account.Id);
                    try {batch.Controller?.Close();}
                    catch(Exception ex) when(ViewUnavailable(ex)) { }
                    if(batch.Slot)webSlots.Release();
                    ScheduleWebCleanup();
                }
            }
        }
    }
    async Task<SiteRatio> ReadRatio(Binding account,FactorLink link,CancellationToken cancel)
    {
        if(account.Kind!=Ledger.WebKind)return await client.Ratio(account,link,cancel);
        Require(link.Provider==account.Provider && link.Binding==account.Id && link.TokenId is >0 and <=9007199254740991,
            "请重新关联远程密钥");
        var data=await WebPricesFor(account,cancel,link.TokenId);
        return data.Ratio(account,link);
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

    static async Task<(JsonElement Available,JsonElement Rates)> ReadGroups(CoreWebView2 web,string site,CancellationToken ct,bool parallel=false)
    {
        if(parallel)
        {
            var pair=Task.WhenAll(SiteGet(web,site,"/groups/available",ct),SiteGet(web,site,"/groups/rates",ct));
            try{var both=await pair;return (both[0],both[1]);}
            catch(Exception) when(!ct.IsCancellationRequested && pair.Exception?.InnerExceptions.All(e=>
                e is InvalidDataException && e.Message is LoginRequired or "站点请求过于频繁，请稍后重试")==true)
            {await Task.Delay(600,ct);}
        }
        var available=await SiteGet(web,site,"/groups/available",ct);
        var rates=await SiteGet(web,site,"/groups/rates",ct);
        return (available,rates);
    }

    async Task<(JsonElement Available,JsonElement Rates)> OpenPrices(WebBatch batch,Binding account,CancellationToken cancel)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var ct=timeout.Token;
        var site=account.Address;
#if DEBUG
        var queued=System.Diagnostics.Stopwatch.StartNew();
#endif
        await webSlots.WaitAsync(ct);
        batch.Slot=true;
#if DEBUG
        if(Option("--smoke")){
            peakViews=Math.Max(peakViews,2-webSlots.CurrentCount);
            maxWait=Math.Max(maxWait,queued.Elapsed.TotalMilliseconds);
        }
#endif
        var controller=batch.Controller=await HiddenWeb(account.Id);
        ct.ThrowIfCancellationRequested();
        Require(ledger.WebAccount(account.Provider)==account,"网页授权已解除");
        var web=controller.CoreWebView2;
        ConfigureWeb(web,site);
        // Background reads need the site client, not the page's visual resources.
        foreach(var kind in new[]{CoreWebView2WebResourceContext.Image,CoreWebView2WebResourceContext.Media,
            CoreWebView2WebResourceContext.Font,CoreWebView2WebResourceContext.Stylesheet})
            web.AddWebResourceRequestedFilter("*",kind);
        web.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.Script);
        web.WebResourceRequested+=(_,e)=>{
            if(e.ResourceContext is CoreWebView2WebResourceContext.Image or CoreWebView2WebResourceContext.Media
                or CoreWebView2WebResourceContext.Font or CoreWebView2WebResourceContext.Stylesheet ||
                e.ResourceContext==CoreWebView2WebResourceContext.Script && !SubKeys.SameOrigin(site,e.Request.Uri))
                e.Response=web.Environment.CreateWebResourceResponse(null,204,"No Content","");
        };
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Loaded(object? sender,CoreWebView2NavigationCompletedEventArgs e)
        {
            if(e.IsSuccess && SubKeys.SameOrigin(site,web.Source))ready.TrySetResult();
            else ready.TrySetException(new InvalidDataException("无法打开站点，请检查网络或重新登录"));
        }
        web.NavigationCompleted+=Loaded;
        try
        {
            // The standalone lookup route loads the site's client without mounting the keys table or sidebar.
            web.Navigate(site+"/key-usage");
            await ready.Task.WaitAsync(ct);
            return await ReadGroups(web,site,ct);
        }
        finally {web.NavigationCompleted-=Loaded;}
    }

    async Task<WebPrices> ReadPrices(WebBatch batch,Binding account,long? tokenId,CancellationToken cancel)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var ct=timeout.Token;
        try
        {
            var (available,rates)=await batch.Groups;
            var web=batch.Controller!.CoreWebView2;
            var site=account.Address;
            var parser=new SubKeys(site,account.User,tokenId);
            var prefix=site+"/api/v1";
            int page=1;
            do
            {
                var path=tokenId!=null?$"/keys/{tokenId}":$"/keys?page={page}&page_size=100";
                ct.ThrowIfCancellationRequested();
                Require(ledger.WebAccount(account.Provider)==account,"网页授权已解除");
                parser.Add(prefix+path,await SiteGet(web,site,path,ct));
                page=parser.NextPage;
            }while(page>0);
            Require(ledger.WebAccount(account.Provider)==account,"网页授权已解除");
            parser.Add(prefix+"/groups/available",available);
            return parser.Add(prefix+"/groups/rates",rates)??throw new InvalidDataException("站点未返回完整倍率");
        }
        catch(OperationCanceledException) when(!cancel.IsCancellationRequested)
        {throw new InvalidDataException("倍率读取超时，请检查网络或重新登录 sub2api 网页");}
    }

    // Invoke the site's own HTTP client in its existing module graph. It handles authentication,
    // expiry and renewal. Never read browser storage, request headers or an auth/login response.
    // Match only the GET we issued, even if the site prefetches the same resource at the same time.
    static async Task<JsonElement> SiteGet(CoreWebView2 web,string site,string path,CancellationToken ct)
    {
        Require(SubKeys.SameOrigin(site,web.Source) && new Uri(web.Source).AbsolutePath.TrimEnd('/')!="/login",LoginRequired);
        var mark=Guid.NewGuid().ToString("N");
        var request=path+(path.Contains('?')?"&":"?")+"_deck="+mark;
        var endpoint=new Uri(site+"/api/v1"+request);
        var result=new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Navigated(object? sender,CoreWebView2SourceChangedEventArgs e)
        {
            if(!SubKeys.SameOrigin(site,web.Source) || new Uri(web.Source).AbsolutePath.TrimEnd('/')=="/login")
                result.TrySetException(new InvalidDataException(LoginRequired));
        }
        async void Response(object? sender,CoreWebView2WebResourceResponseReceivedEventArgs e)
        {
            try
            {
                if(result.Task.IsCompleted || ct.IsCancellationRequested || e.Request.Method!="GET" ||
                   !SubKeys.SameOrigin(site,e.Request.Uri) || !SubKeys.SameOrigin(site,web.Source))return;
                var uri=new Uri(e.Request.Uri);
                if(uri.AbsolutePath!=endpoint.AbsolutePath || System.Web.HttpUtility.ParseQueryString(uri.Query)["_deck"]!=mark)return;
                if(e.Response.StatusCode==401)return; // The site's client can refresh and retry.
                if(e.Response.StatusCode==404 && path.StartsWith("/keys/",StringComparison.Ordinal))
                    throw new InvalidDataException("密钥已失效或不再使用固定分组");
                Require(e.Response.StatusCode!=429,"站点请求过于频繁，请稍后重试");
                if(e.Response.StatusCode==403)throw new InvalidDataException("无法读取站点数据，请检查账户权限");
                if(e.Response.StatusCode==404)throw new InvalidDataException("站点不支持此接口，请核对站点地址");
                Require(e.Response.StatusCode==200,"站点请求失败，请检查网络后重试");
                using var stream=await e.Response.GetContentAsync().WaitAsync(ct);
                const int limit=4*1024*1024;
                Require(stream!=null && (!stream.CanSeek || stream.Length<=limit),"站点响应过大");
                using var content=new System.Net.Http.StreamContent(stream!);
                await content.LoadIntoBufferAsync(limit,ct);
                using var doc=await JsonDocument.ParseAsync(await content.ReadAsStreamAsync(ct),cancellationToken:ct).ConfigureAwait(false);
                Require(doc.RootElement.GetProperty("code").GetInt32()==0,LoginRequired);
                result.TrySetResult(doc.RootElement.Clone());
            }
            catch(Exception ex){result.TrySetException(ex is InvalidDataException?ex:new InvalidDataException("站点数据不完整，请重新加载"));}
        }
        web.WebResourceResponseReceived+=Response;
        web.SourceChanged+=Navigated;
        try
        {
            var script=$$"""
                (()=>{
                  if(location.origin!=={{JsonSerializer.Serialize(site)}})return false;
                  const entry=Array.from(document.scripts).find(s=>s.type==='module'&&s.src&&new URL(s.src).origin===location.origin);
                  if(!entry)return false;
                  const key='deck{{mark}}';
                  import(entry.src).then(module=>{
                    const clients=Object.values(module).filter(c=>typeof c?.get==='function'&&
                      typeof c.defaults?.baseURL==='string'&&new URL(c.defaults.baseURL,location.href).href.replace(/\/$/,'')===location.origin+'/api/v1');
                    if(clients.length!==1){window[key]='unsupported';return}
                    return clients[0].get({{JsonSerializer.Serialize(request)}}).catch(e=>{window[key]=e?.status===401?'expired':'failed'});
                  }).catch(()=>{window[key]='unsupported'});
                  return true;
                })()
                """;
            Require(await web.ExecuteScriptAsync(script).WaitAsync(ct)=="true","站点登录页尚未就绪，请稍后再试");
            while(!result.Task.IsCompleted)
            {
                if(await Task.WhenAny(result.Task,Task.Delay(350,ct))==result.Task)break;
                ct.ThrowIfCancellationRequested();
                var error=await web.ExecuteScriptAsync($"window.deck{mark}").WaitAsync(ct);
                if(result.Task.IsCompleted)break;
                if(error=="\"expired\"")throw new InvalidDataException(LoginRequired);
                if(error=="\"unsupported\"")throw new InvalidDataException("站点不支持此网页登录方式，请使用账户访问令牌");
                if(error=="\"failed\"")throw new InvalidDataException("站点请求失败，请检查网络或重新登录");
            }
            return await result.Task;
        }
        finally
        {
            web.WebResourceResponseReceived-=Response;
            web.SourceChanged-=Navigated;
        }
    }
}
