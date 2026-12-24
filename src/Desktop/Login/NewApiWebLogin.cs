using System.Net.Http;
using Microsoft.Web.WebView2.Core;

namespace Deck;

internal partial class Shell
{
    async Task<LoginResult> NewApiWebLogin(string provider,string address,Action<string> progress)
    {
        const string kind="New API";
        const string instruction="请在站点网页完成登录和人机验证。登录成功后点击「登录后连接」。";
        var site=Ledger.Site(kind,address);
        var old=await Task.Run(()=>ledger.Remote(provider),ending.Token);
        ending.Token.ThrowIfCancellationRequested();
        var (dialog,browser,read,retry,abort,status)=LoginControls(site,true);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ending.Token);
        using var onExit=ending.Token.Register(()=>Dispatcher.InvokeAsync(()=>{if(dialog.IsVisible)dialog.Close();}));
        loginWindow=dialog;
        var outcome=Cancelled;
        JsonElement? authorization=null;
        CancellationTokenSource? checking=null;
        int attempt=0;
        bool saving=false;
        void ShowStage(string message){status.Text=message;progress(message);}
        void Navigate()
        {
            ++attempt;
            authorization=null;
            read.IsEnabled=false;
            outcome=Cancelled;
            ShowStage(instruction);
            browser.CoreWebView2!.Navigate(site+"/login");
        }
        async Task Initialize()
        {
            retry.IsEnabled=false;
            ShowStage("正在打开站点登录页…");
            try
            {
                var env=await environment.Value.WaitAsync(stop.Token);
                var options=env.CreateCoreWebView2ControllerOptions();
                options.IsInPrivateModeEnabled=true;
                await browser.EnsureCoreWebView2Async(env,options).WaitAsync(stop.Token);
                var web=browser.CoreWebView2!;
                ConfigureWeb(web,site);
#if DEBUG
                if(Option("--smoke") && site=="https://new-web.invalid")MockNewApiPage(web,site);
#endif
                web.ProcessFailed+=(_,_)=>ShowStage("登录页面停止响应，请关闭窗口后重试。");
                web.NavigationCompleted+=(_,e)=>{
                    if(!e.IsSuccess && e.WebErrorStatus!=CoreWebView2WebErrorStatus.OperationCanceled && authorization==null)
                        ShowStage("登录页未加载完成，可点击「重新加载」。");
                };
                web.WebResourceResponseReceived+=async (_,e)=>{
                    if(stop.IsCancellationRequested || checking!=null || e.Request.Method!="POST" ||
                        !SubKeys.SameOrigin(site,e.Request.Uri) || !SubKeys.SameOrigin(site,web.Source) ||
                        e.Response.StatusCode!=200 || new Uri(e.Request.Uri).AbsolutePath is not
                        ("/api/user/login" or "/api/user/login/2fa" or "/api/user/login/verify" or
                         "/api/user/passkey/login/finish" or "/api/user/auth/refresh"))return;
                    var version=attempt;
                    try
                    {
                        using var stream=await e.Response.GetContentAsync().WaitAsync(stop.Token);
                        const int limit=256*1024;
                        if(stream==null || stream.CanSeek && stream.Length>limit)return;
                        using var content=new StreamContent(stream);
                        await content.LoadIntoBufferAsync(limit,stop.Token);
                        using var document=await JsonDocument.ParseAsync(await content.ReadAsStreamAsync(stop.Token),
                            cancellationToken:stop.Token);
                        var result=document.RootElement;
                        if(stop.IsCancellationRequested || attempt!=version || checking!=null ||
                            !SubKeys.SameOrigin(site,web.Source) || !result.TryGetProperty("success",out var success) ||
                            success.ValueKind!=JsonValueKind.True || !result.TryGetProperty("data",out var data) ||
                            data.ValueKind!=JsonValueKind.Object ||
                            data.TryGetProperty("require_2fa",out var otp) && otp.ValueKind==JsonValueKind.True ||
                            data.TryGetProperty("require_verification",out var verify) && verify.ValueKind==JsonValueKind.True)return;
                        var user=data.TryGetProperty("user",out var nested)?nested:data;
                        if(user.ValueKind!=JsonValueKind.Object || !user.TryGetProperty("id",out var id) ||
                            id.ValueKind!=JsonValueKind.Number || !id.TryGetInt64(out var n) || n<=0)return;
                        authorization=data.Clone();
                        ShowStage("网页已登录，点击「登录后连接」核对账户并保存授权。");
                        read.IsEnabled=true;
                    }
                    catch(Exception ex) when(ex is OperationCanceledException or IOException or HttpRequestException or
                        JsonException or InvalidOperationException or System.Runtime.InteropServices.COMException) { }
                };
                Navigate();
            }
            catch(Exception) when(!stop.IsCancellationRequested)
            {
                outcome=new("unsupported","登录窗口初始化失败，请重新加载。");
                ShowStage(outcome.Message);
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
            finally{retry.IsEnabled=!stop.IsCancellationRequested;}
        }
        dialog.Closing+=(_,e)=>e.Cancel=saving && !ending.IsCancellationRequested;
        dialog.Closed+=(_,_)=>stop.Cancel();
        dialog.Loaded+=async (_,_)=>await Initialize();
        retry.Click+=async (_,_)=>{if(browser.CoreWebView2==null)await Initialize();else Navigate();};
        abort.Click+=(_,_)=>checking?.Cancel();
        read.Click+=async (_,_)=>{
            if(!read.IsEnabled || checking!=null || authorization is not {} data ||
                browser.CoreWebView2 is not {} web || !SubKeys.SameOrigin(site,web.Source))return;
            using var task=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            checking=task;
            read.IsEnabled=retry.IsEnabled=false;
            abort.Visibility=Visibility.Visible;
            try
            {
                ShowStage("正在核对账户…");
                var ct=task.Token;
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                async Task<string?> Cookie(string path,string name)
                {
                    var cookies=await web.CookieManager.GetCookiesAsync(site+path).WaitAsync(timeout.Token);
                    return cookies.Where(c=>c.Name==name).OrderByDescending(c=>c.Path.Length).FirstOrDefault()?.Value;
                }
                var bearer=data.TryGetProperty("access_token",out var access) && access.ValueKind==JsonValueKind.String;
                var session=bearer?null:await Cookie("/api/user/self","session");
                var refresh=bearer?await Cookie("/api/user/auth/refresh","new_api_refresh"):null;
                var (user,grant)=await client.CompleteNewApiWebLogin(site,data,session,refresh,timeout.Token);
                ct.ThrowIfCancellationRequested();
                if(old!=null && (old.Kind!=kind || old.Address!=site || old.User!=user) &&
                    MessageBox.Show(dialog,"登录的账户或站点已变化。确认更换远程账户并重新建立余额基线？",
                        "更换远程账户",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
                {
                    ShowStage("已取消更换，原授权保留。");
                    return;
                }
                ct.ThrowIfCancellationRequested();
                ShowStage("正在保存账户授权…");
                abort.IsEnabled=false;
                saving=true;
                try {await Work(()=>{ct.ThrowIfCancellationRequested();StoreLogin(provider,kind,site,user,grant,old);return null;});}
                finally {saving=false;}
                outcome=AccountConnected;
                if(dialog.IsVisible)dialog.Close();
            }
            catch(OperationCanceledException)
            {
                if(!stop.IsCancellationRequested)
                {
                    outcome=task.IsCancellationRequested?Cancelled:new("timeout","核对账户超时，请重试。");
                    ShowStage(outcome.Message);
                }
            }
            catch(Exception ex)
            {
                if(!stop.IsCancellationRequested){outcome=LoginFailure(ex);ShowStage(outcome.Message);}
            }
            finally
            {
                checking=null;
                if(!stop.IsCancellationRequested)
                {
                    read.IsEnabled=retry.IsEnabled=abort.IsEnabled=true;
                    abort.Visibility=Visibility.Collapsed;
                }
            }
        };
#if DEBUG
        if(Option("--smoke"))RunLoginFixture(dialog,read,abort,retry);
#endif
        try {dialog.ShowDialog();}
        finally {browser.Dispose();dialog.Content=null;ScheduleWebCleanup();}
        return outcome;
    }
}
