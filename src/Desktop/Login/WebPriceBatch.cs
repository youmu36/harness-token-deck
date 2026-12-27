using System.Collections.Generic;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using static Deck.Rules;

namespace Deck;

internal partial class Shell
{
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
            return await ReadGroups(web,site,ct,!Option("--serial-groups"));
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
}
