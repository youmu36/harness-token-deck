using System.Net.Http;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;


namespace Deck;

internal partial class Shell
{
    Window? loginWindow;
    bool loggingIn;
    CancellationTokenSource? emailRequest;
    int emailRequestId;
    record LoginResult(string Status,string Message);
    static readonly LoginResult Cancelled=new("cancelled","已取消登录，原授权保留");
    static readonly LoginResult AccountConnected=new("connected","已连接远程账户");
    static LoginResult LoginFailure(Exception ex)
    {
        var message=RemoteClient.Failure(ex);
        return ex switch
        {
            IOException or UnauthorizedAccessException or CryptographicException or Microsoft.Data.Sqlite.SqliteException
                =>new("save","保存授权失败，请检查文件权限后重试"),
            JsonException or KeyNotFoundException or FormatException or InvalidOperationException
                =>new("unsupported","站点响应不兼容，请检查接口支持"),
            HttpRequestException {StatusCode:System.Net.HttpStatusCode.Forbidden}
                =>new("denied","站点拒绝访问，请检查账户权限"),
            HttpRequestException {StatusCode:System.Net.HttpStatusCode.Unauthorized}
                =>new("verification","账户验证未通过，请核对登录信息后重试"),
            HttpRequestException {StatusCode:System.Net.HttpStatusCode.NotFound}
                =>new("unsupported","站点不支持此登录接口，请核对站点地址"),
            HttpRequestException {StatusCode:System.Net.HttpStatusCode.TooManyRequests}
                =>new("network","站点请求过于频繁，请稍后重试"),
            HttpRequestException=>new("network",message+"，请检查网络后重试"),
            _ when message.Contains("超时")=>new("timeout",message),
            _ when message.Contains("权限") || message.Contains("停用")=>new("denied",message),
            _ when message.Contains("验证") || message==LoginRequired=>new("verification",message),
            _ when message.Contains("不支持") || message.Contains("站点数据不完整")=>new("unsupported",message),
            _ when message.Contains("网络") || message.Contains("请求过于频繁")=>new("network",message),
            _=>new("failed",message)
        };
    }
    async Task<LoginResult> StartLogin(string provider,string host,string method,int request)
    {
        if(loggingIn)
        {
            if(loginWindow is {IsVisible:true})loginWindow.Activate();
            return new("busy","已有登录正在进行，请先完成或取消");
        }
        loggingIn=true;
        void Progress(string text)=>Post(new {login=new {provider,request,text,cancellable=emailRequest!=null}});
        try
        {
            await Task.Yield();
            emailRequestId=request;
            if(method=="webLogin")return await WebLogin(provider,host,Progress);
            if(method=="newApiWebLogin")return await NewApiWebLogin(provider,host,Progress);
            try
            {
                return await Login(provider,host,Progress,method=="newApiLogin")?
                    AccountConnected:Cancelled;
            }
            catch(RemoteClient.NewApiWebLoginRequired){return await NewApiWebLogin(provider,host,Progress);}
        }
        catch(Exception ex){return LoginFailure(ex);}
        finally{loggingIn=false;loginWindow=null;}
    }
    async Task<bool> Login(string provider,string host,Action<string> progress,bool newApi)
    {
        var kind=newApi?"New API":"sub2api 账户";
        var site=Ledger.Site(kind,host);
        var old=await Task.Run(()=>ledger.Remote(provider),ending.Token);
        ending.Token.ThrowIfCancellationRequested();
        if(newApi)
        {
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(ending.Token);
            emailRequest=stop;
            try
            {
                progress("正在读取站点设置…");
                await client.CheckNewApiPasswordLogin(site,stop.Token);
                stop.Token.ThrowIfCancellationRequested();
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested){return false;}
            finally{emailRequest=null;}
        }
        string? Code()
        {
            var otp=new CredentialWindow(this,ledger.Settings.Dark,site,"动态码",false,false);
            loginWindow=otp;
            try{return otp.ShowDialog()==true?otp.Secret.Password:null;}
            finally{otp.Secret.Clear();}
        }
        var dialog=new CredentialWindow(this,ledger.Settings.Dark,site,newApi?"New API 登录":"登录",false,old!=null);
        if(newApi && old!=null)
        {
            try
            {
                if(client.RememberedLogin(old,site) is {} saved)
                {
                    dialog.Email.Text=saved.Username;
                    dialog.Secret.Password=saved.Password;
                    dialog.Remember.IsChecked=true;
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException or JsonException)
            { /* A missing grant must not prevent manual login. */ }
        }
        loginWindow=dialog;
#if DEBUG
        if(Option("--smoke") && site is "https://keys.invalid" or "https://new.invalid")SubmitFixture(dialog);
#endif
        progress(newApi?"请在登录窗口填写用户名或邮箱和密码":"请在登录窗口填写邮箱和密码");
        (string? User,string Grant) result;
        async Task<(string? User,string Grant)> Authenticate(CancellationToken cancel)
        {
            if(newApi)return await client.SignInNewApi(site,dialog.Email.Text.Trim(),dialog.Secret.Password,
                dialog.Remember.IsChecked==true,Code,cancel,progress);
            return (null,await client.SignIn(site,dialog.Email.Text.Trim(),dialog.Secret.Password,Code,cancel,progress));
        }
        try
        {
            if(dialog.ShowDialog()!=true)return false;
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(ending.Token);
            emailRequest=stop;
            var login=Authenticate(stop.Token);
            dialog.Secret.Clear();
            jobs.Add(login);
            try{result=await login;stop.Token.ThrowIfCancellationRequested();}
            catch(OperationCanceledException) when(stop.IsCancellationRequested){return false;}
            finally{emailRequest=null;jobs.Remove(login);}
        }
        catch(RemoteClient.LoginCancelled){return false;}
        finally{dialog.Secret.Clear();dialog.Email.Clear();}
        progress("正在保存账户授权…");
        await Work(()=>{StoreLogin(provider,kind,site,result.User,result.Grant,old);return null;});
        return true;
    }
    void StoreLogin(string provider,string kind,string site,string? user,string result,Binding? old)
    {
        var id=Guid.NewGuid().ToString("N");
        var bytes=Encoding.UTF8.GetBytes(result);
        try
        {
            File.WriteAllBytes(KeyPath(id),ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser));
            ending.Token.ThrowIfCancellationRequested();
            ledger.Bind(provider,kind,site,user,id,expectedBinding:old?.Id??"");
        }
        catch{File.Delete(KeyPath(id));throw;}
        finally{CryptographicOperations.ZeroMemory(bytes);}
        if(old is {KeyGroup:null})
        {
            try{File.Delete(KeyPath(old.Id));}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            {Dispatcher.InvokeAsync(()=>Post(new {cleanup="已连接，旧凭据清理待重试"}));}
        }
    }
}
