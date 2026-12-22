using System.Net.Http;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;


namespace Deck;
internal partial class Shell
{
    readonly HttpClient remoteHttp=new(new HttpClientHandler { AllowAutoRedirect=false,UseCookies=false });
    readonly RemoteClient client;
    readonly BalanceClock balances;
    readonly FactorClock factors;
    string KeyPath(string id)
    {
        Rules.Require(Guid.TryParseExact(id,"N",out _));
        return Path.Combine(home,id+".protected");
    }
    string Unlock(string id)=>AccountStore.Unlock(home,id);
    void SaveGrant(Binding binding,string grant)
    {
        Rules.Require(binding.Kind=="sub2api 账户" && ledger.CredentialFile(binding)==binding.Id);
        var bytes=Encoding.UTF8.GetBytes(grant);
        var target=KeyPath(binding.Id);
        var tmp=target+"."+Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(tmp,ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser));
            File.Replace(tmp,target,null);
        }
        finally{CryptographicOperations.ZeroMemory(bytes);File.Delete(tmp);}
    }
    Window? loginWindow;
    bool loggingIn;
    CancellationTokenSource? emailRequest;
    int emailRequestId;
    record LoginResult(string Status,string Message);
    static readonly LoginResult Cancelled=new("cancelled","已取消登录，原授权保留");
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
    async Task<LoginResult> StartLogin(string provider,string host,bool web,int request)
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
            if(web)return await WebLogin(provider,host,Progress);
            emailRequestId=request;
            return await Login(provider,host,Progress)?new("connected","已登录，正在建立余额基线"):Cancelled;
        }
        catch(Exception ex){return LoginFailure(ex);}
        finally{loggingIn=false;loginWindow=null;}
    }
    async Task<bool> Login(string provider,string host,Action<string> progress)
    {
        var site=Ledger.Site("sub2api 账户",host);
        var old=await Task.Run(()=>ledger.Remote(provider),ending.Token);
        ending.Token.ThrowIfCancellationRequested();
        string? Code()
        {
            var otp=new CredentialWindow(this,ledger.Settings.Dark,site,"动态码",false,false);
            loginWindow=otp;
            try{return otp.ShowDialog()==true?otp.Secret.Password:null;}
            finally{otp.Secret.Clear();}
        }
        var dialog=new CredentialWindow(this,ledger.Settings.Dark,site,"登录",false,old!=null);
        loginWindow=dialog;
#if DEBUG
        if(Option("--smoke") && site=="https://keys.invalid")SubmitFixture(dialog);
#endif
        progress("请在登录窗口填写邮箱和密码");
        string result;
        try
        {
            if(dialog.ShowDialog()!=true)return false;
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(ending.Token);
            emailRequest=stop;
            var login=client.SignIn(site,dialog.Email.Text.Trim(),dialog.Secret.Password,Code,stop.Token,progress);
            dialog.Secret.Clear();
            jobs.Add(login);
            try{result=await login;stop.Token.ThrowIfCancellationRequested();}
            catch(OperationCanceledException) when(stop.IsCancellationRequested){return false;}
            finally{emailRequest=null;jobs.Remove(login);}
        }
        catch(RemoteClient.LoginCancelled){return false;}
        finally{dialog.Secret.Clear();dialog.Email.Clear();}
        progress("正在保存账户授权…");
        await Work(()=>{StoreLogin(provider,site,result,old);return null;});
        return true;
    }
    void StoreLogin(string provider,string site,string result,Binding? old)
    {
        var id=Guid.NewGuid().ToString("N");
        var bytes=Encoding.UTF8.GetBytes(result);
        try
        {
            File.WriteAllBytes(KeyPath(id),ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser));
            ending.Token.ThrowIfCancellationRequested();
            ledger.Bind(provider,"sub2api 账户",site,null,id,expectedBinding:old?.Id??"");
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
    KeyMatch Detect(Source source,string? provider=null)
    {
        string? reason=null;
        var result=Sources.Locations.Identify(source,Environment.GetEnvironmentVariable,(key,api)=>
        {
            var candidate=ledger.MatchKey(key,api,Unlock);
            reason=candidate.Reason;
            return candidate.GroupId;
        },provider);
        return result.GroupId==null && reason!=null?result with {Reason=reason}:result;
    }
    bool Reuse(string provider,string kind,string host,string group)
    {
        Rules.Require(kind is "DeepSeek" or "sub2api","账户查询需要单独授权");
        var site=Ledger.Site(kind,host);
        var label=ledger.GroupLabel(provider,group);
        var key=ledger.MatchCandidates().SingleOrDefault(g=>g.Group==group);
        Rules.Require(key.File!=null,"请先为此价格组绑定密钥");
        var old=ledger.Remote(provider);
        if(MessageBox.Show(this,$"将向以下站点发送「{label}」的完整调用密钥以查询余额。\n\n{site}\n\n请核对这是签发密钥的站点。换绑将重新建立余额基线。确认授权？",
            "确认复用价格组密钥",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return false;
        ledger.Bind(provider,kind,site,null,keyGroup:group,expectedFile:key.File,confirmedSite:site);
        if(old is {KeyGroup:null})File.Delete(KeyPath(old.Id));
        return true;
    }
    bool Connect(string provider,string kind,string host,string? user,string? group=null)
    {
        var old=ledger.Remote(provider);
        var target=group==null ? $"{kind}  ·  {Ledger.Site(kind,host)}" : ledger.GroupLabel(provider,group);
        var dialog=new CredentialWindow(this,ledger.Settings.Dark,target,kind,group!=null,old!=null);
        if(dialog.ShowDialog()!=true){dialog.Secret.Clear();return false;}
        var secret=dialog.Secret.Password.Trim(); dialog.Secret.Clear();
        var id=Guid.NewGuid().ToString("N");
        var bytes=Encoding.UTF8.GetBytes(secret);
        string? previous=null;
        try
        {
            Rules.Require(bytes.Length>0);
            File.WriteAllBytes(KeyPath(id),ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser));
            if(group==null) ledger.Bind(provider,kind,host,user,id);
            else previous=ledger.SetGroupKey(group,new(id,RemoteClient.MaskKey(secret)));
        }
        catch { File.Delete(KeyPath(id)); throw; }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        if(group!=null) { if(previous!=null) File.Delete(KeyPath(previous)); return true; }
        if(old is {KeyGroup:null})File.Delete(KeyPath(old.Id));
        return true;
    }
}
