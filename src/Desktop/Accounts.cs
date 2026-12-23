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
        Rules.Require((binding.Kind is "sub2api 账户" or "New API") && ledger.CredentialFile(binding)==binding.Id);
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
