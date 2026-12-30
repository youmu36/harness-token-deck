using Microsoft.Web.WebView2.Core;
using static Deck.Rules;

namespace Deck;

internal partial class Shell
{
    bool collectingReceipts;
    async Task<ReceiptReview?> OpenReceipts(JsonElement args)
    {
        Require(!collectingReceipts && !loggingIn,"请先完成或关闭其他站点窗口");
        var a=new QueryArgs(args);
        var scope=ledger.ReceiptScope(a.Str("provider"),a.Opt("candidateId"),a.Read<bool>("history"),a.Opt("paidUnit"));
        var url=PageEvidence.ValidateUrl(scope.Binding,a.Opt("address"));
        var site=new Uri(url).GetLeftPart(UriPartial.Authority);
        if(site!=scope.Binding.Address && MessageBox.Show(this,$"将在独立窗口打开 {site}，请重新登录并核对同一账户。继续吗？",
            "核对备用入口",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return null;
        var first=a.Opt("first");
        var intervals=first!=null && scope.Binding.Kind=="New API"?ReceiptInterval.Months(first,scope.Through,scope.Offset):null;
        var confirmed=!scope.History || intervals!=null && args.TryGetProperty("whole",out var all) && all.GetBoolean();
        collectingReceipts=true;
        try{return await ReadReceiptWindow(site,url,scope,intervals,confirmed,args.TryGetProperty("privateWindow",out var priv) && priv.GetBoolean());}
        finally{collectingReceipts=false;}
    }
    async Task<ReceiptReview?> ReadReceiptWindow(string site,string url,ReceiptContext scope,ReceiptInterval[]? intervals,bool confirmed,bool privateWindow)
    {
        var isNew=scope.Binding.Kind=="New API";
        var (dialog,browser,read,retry,abort,status)=LoginControls(site);
        dialog.Title="只读核对充值 · "+site;
        read.Content="从当前页收集";
        abort.Content="停止读取";
        var wallet=isNew && new Uri(url).AbsolutePath.TrimEnd('/')=="/wallet";
        Require(!wallet || intervals==null,"按月分段请使用通用日志页");
        var kind=wallet?"wallet":isNew?"log":new Uri(url).AbsolutePath.Contains("redeem",StringComparison.Ordinal)?"activity":"order";
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ending.Token);
        using var close=ending.Token.Register(()=>Dispatcher.InvokeAsync(()=>{if(dialog.IsVisible)dialog.Close();}));
        CancellationTokenSource? reading=null;
        ReceiptPageOwner? owner=null;
        ReceiptRange? orders=null,activity=null,result=null;
        Task? work=null;
        void Guide()
        {
            status.Text=kind switch
            {
                "wallet"=>"请打开订单历史，清空搜索条件，核实分页范围。近期订单仅供核对。",
                "log"=>"登录后进入使用日志，选择充值和日期并搜索。仅全部时间可作为全期依据。",
                "order"=>"在「我的订单」中核对全部余额订单，收集后将转到最近活动。",
                _=>"进入「兑换」的最近活动，核对到账。不会读取兑换码或嵌入的商城。"
            };
        }
        async Task Initialize()
        {
            try
            {
                var env=await environment.Value.WaitAsync(stop.Token);
                var shared=!privateWindow && scope.CandidateId==null && scope.Binding.Address==site?scope.Binding.LoginProfile:null;
                var options=shared==null?env.CreateCoreWebView2ControllerOptions():WebOptions(env,shared,true);
                if(shared==null)
                {
                    options.IsInPrivateModeEnabled=true;
                    options.ProfileName="review-"+Guid.NewGuid().ToString("N");
                }
                await browser.EnsureCoreWebView2Async(env,options).WaitAsync(stop.Token);
                var web=browser.CoreWebView2!;
                ConfigureWeb(web,site);
                owner=new(web,site,scope);
                owner.Start();
#if DEBUG
                if(Option("--smoke"))MockReceiptPage(web,site);
#endif
                web.NavigationStarting+=(_,e)=>{if(!e.Cancel)read.IsEnabled=false;};
                web.NavigationCompleted+=(_,e)=>
                {
                    if(stop.IsCancellationRequested)return;
                    read.IsEnabled=e.IsSuccess && SubKeys.SameOrigin(site,web.Source) && reading==null;
                    retry.IsEnabled=reading==null;
                    if(!e.IsSuccess)status.Text="记录页加载失败，请检查网络后重新加载。";
                };
                Guide();
                web.Navigate(url);
            }
            catch(Exception) when(stop.IsCancellationRequested){ }
            catch(Exception){status.Text="独立窗口初始化失败，请关闭后重试或选择手动填写。";}
        }
        async Task Collect()
        {
            using var ct=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            ct.CancelAfter(TimeSpan.FromMinutes(3));
            reading=ct;
            read.IsEnabled=retry.IsEnabled=false;
            abort.Visibility=Visibility.Visible;
            try
            {
                status.Text="正在核对账户和记录范围…";
                var web=browser.CoreWebView2!;
                owner!.Begin();
                browser.IsEnabled=false;
                var range=intervals==null?await CollectPages(web,site,scope,owner,kind,text=>status.Text=text,ct.Token):
                    await ReadMonths(web,site,scope,owner,intervals,confirmed,text=>status.Text=text,ct.Token);
                ct.Token.ThrowIfCancellationRequested();
                if(isNew)result=range;
                else
                {
                    if(kind=="order")orders=range;else activity=range;
                    if(orders==null || activity==null)
                    {
                        kind=orders==null?"order":"activity";
                        Guide();
                        web.Navigate(site+(orders==null?"/orders":"/redeem"));
                        return;
                    }
                    var pairs=await Task.Run(()=>PageEvidence.Suggest(orders.Rows,activity.Rows,scope.Offset),ct.Token);
                    var unmatched=pairs.UnmatchedOrders.Length;
                    var complete=orders.Complete && activity.Complete && unmatched==0 &&
                        !orders.Rows.Any(r=>r.Review && r.Kind!="order");
                    result=new(pairs.Activity,complete,complete?null:orders.Issue??activity.Issue??
                        $"有 {unmatched} 笔未配对订单或币种待核对，仅供参考",orders.Pages+activity.Pages);
                }
                if(dialog.IsVisible)dialog.Close();
            }
            catch(Exception ex) when(!stop.IsCancellationRequested)
            {
#if DEBUG
                if(Option("--smoke"))File.WriteAllText(Path.Combine(home,"receipt-failure.txt"),ex.GetType().Name+" "+(ex is InvalidDataException?ex.Message:""));
#endif
                status.Text=ex is OperationCanceledException?"已停止读取，原账目保留。":ex is InvalidDataException?ex.Message:
                    "无法识别当前列表，请核对登录、筛选和页码，或手动填写。";
            }
            catch(Exception) when(stop.IsCancellationRequested){ }
            finally
            {
                reading=null;
                if(!stop.IsCancellationRequested)
                {
                    abort.Visibility=Visibility.Collapsed;
                    browser.IsEnabled=true;
                    read.IsEnabled=retry.IsEnabled=true;
                }
            }
        }
        dialog.Closed+=(_,_)=>stop.Cancel();
        dialog.Loaded+=(_,_)=>work=Initialize();
        retry.Click+=(_,_)=>browser.CoreWebView2?.Reload();
        abort.Click+=(_,_)=>reading?.Cancel();
        read.Click+=(_,_)=>{if(read.IsEnabled && reading==null)work=Collect();};
#if DEBUG
        if(Option("--smoke"))RunReceiptFixture(dialog,read);
#endif
        try
        {
            dialog.ShowDialog();
            if(work!=null)await work;
        }
        finally
        {
            stop.Cancel();
            owner?.Dispose();
            browser.Dispose();
            dialog.Content=null;
            ScheduleWebCleanup();
        }
        if(result==null)return null;
        return await Task.Run(()=>ledger.StageReceipts(scope,scope.Owner,result),ending.Token);
    }
}
