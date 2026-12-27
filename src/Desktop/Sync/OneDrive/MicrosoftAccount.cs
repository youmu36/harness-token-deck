using Microsoft.Identity.Client;
using System.Net.Http;
using System.Security.Cryptography;
using static Deck.Rules;

namespace Deck;

internal sealed class MicrosoftAccount : IDisposable
{
    const string Scope="https://graph.microsoft.com/Files.ReadWrite.AppFolder";
    readonly string file;
    readonly IPublicClientApplication app;
    readonly HttpClient http=new(new HttpClientHandler {AllowAutoRedirect=false,UseCookies=false})
        {Timeout=TimeSpan.FromSeconds(40)};
    readonly string clientId;
    IAccount? account;
    Cache? saved;
    bool persist;
    byte[]? initial;
    sealed record Cache(string ClientId,string Account,string Environment,string Root,string Space,byte[] Data);
    internal GraphStore? Store {get;private set;}
    internal string? Space=>saved?.Space;
    internal string? EnvironmentName=>saved?.Environment;
    internal MicrosoftAccount(string home,string id)
    {
        Require(Guid.TryParse(id,out _),"请先配置微软桌面应用的公开客户端 ID");
        clientId=id;
        file=Path.Combine(home,"onedrive.protected");
        app=PublicClientApplicationBuilder.Create(id)
            .WithAuthority(AzureCloudInstance.AzurePublic,Microsoft.Identity.Client.AadAuthorityAudience.PersonalMicrosoftAccount)
            .WithRedirectUri("http://localhost").Build();
        app.UserTokenCache.SetBeforeAccess(args=>
        {
            if(saved!=null)args.TokenCache.DeserializeMsalV3(saved.Data);
        });
        app.UserTokenCache.SetAfterAccess(args=>
        {
            if(!args.HasStateChanged)return;
            var data=args.TokenCache.SerializeMsalV3();
            if(persist && saved!=null)Persist(saved with {Data=data});
            else
            {
                if(initial!=null)CryptographicOperations.ZeroMemory(initial);
                initial=data;
            }
        });
    }
    void Persist(Cache cache)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(cache);
        var temp=file+".new";
        try
        {
            File.WriteAllBytes(temp,ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser));
            File.Move(temp,file,true);
            if(saved!=null && saved.Data!=cache.Data)CryptographicOperations.ZeroMemory(saved.Data);
            saved=cache;
        }
        finally{CryptographicOperations.ZeroMemory(bytes);File.Delete(temp);}
    }
    async Task<string> Token(bool refresh,CancellationToken ct)
    {
        Require(account!=null,"请重新连接 OneDrive");
        var result=await app.AcquireTokenSilent([Scope],account).WithForceRefresh(refresh).ExecuteAsync(ct).ConfigureAwait(false);
        Require(result.Account.HomeAccountId.Identifier==account!.HomeAccountId.Identifier,"微软账户已改变，请重新连接");
        return result.AccessToken;
    }
    internal async Task<GraphStore> SignIn(string environment,CancellationToken ct)
    {
        var result=await app.AcquireTokenInteractive([Scope]).WithPrompt(Prompt.SelectAccount)
            .WithUseEmbeddedWebView(false).ExecuteAsync(ct).ConfigureAwait(false);
        account=result.Account;
        var target=new GraphStore(new GraphRequests(http,Token),environment);
        await target.Open(null,null,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        Persist(new(clientId,account.HomeAccountId.Identifier,environment,target.RootId,target.Space,initial??throw new InvalidDataException("授权未能保存，请重新连接")));
        initial=null;
        persist=true;
        return Store=target;
    }
    internal async Task<GraphStore> Resume(string space,CancellationToken ct)
    {
        if(saved==null)
        {
            Require(File.Exists(file),"此设备没有云端授权，请重新连接");
            var bytes=ProtectedData.Unprotect(await File.ReadAllBytesAsync(file,ct).ConfigureAwait(false),null,DataProtectionScope.CurrentUser);
            try{saved=JsonSerializer.Deserialize<Cache>(bytes)??throw new InvalidDataException("请重新连接 OneDrive");}
            finally{CryptographicOperations.ZeroMemory(bytes);}
            Require(saved.ClientId==clientId && space==saved.Space,"设备授权与空间不匹配，请重新连接");
            account=(await app.GetAccountsAsync().ConfigureAwait(false)).SingleOrDefault(a=>a.HomeAccountId.Identifier==saved.Account);
            Require(account!=null,"该微软账户需重新登录");
            persist=true;
        }
        Require(space==saved.Space && saved.ClientId==clientId && account?.HomeAccountId.Identifier==saved.Account,
            "设备授权与空间不匹配，请重新连接");
        var target=Store??new GraphStore(new GraphRequests(http,Token),saved.Environment);
        await target.Open(saved.Root,saved.Space,ct).ConfigureAwait(false);
        return Store=target;
    }
    internal void Disconnect()
    {
        persist=false;
        File.Delete(file);File.Delete(file+".new");
        Dispose();
    }
    public void Dispose()
    {
        persist=false;
        if(saved!=null)CryptographicOperations.ZeroMemory(saved.Data);
        if(initial!=null)CryptographicOperations.ZeroMemory(initial);
        initial=null;saved=null;account=null;Store=null;
        http.Dispose();
    }
}
