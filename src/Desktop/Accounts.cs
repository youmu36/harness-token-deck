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
    readonly ReceiptCoordinator receipts;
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
    string? ReadSecret(string target,string kind,bool group,bool replacing)
    {
        var dialog=new CredentialWindow(this,ledger.Settings.Dark,target,kind,group,replacing);
#if DEBUG
        if(Option("--smoke") && (group || target.EndsWith(".invalid",StringComparison.Ordinal)))
        {
            dialog.WindowStartupLocation=WindowStartupLocation.Manual;
            dialog.Left=-15000;dialog.ShowActivated=false;dialog.ShowInTaskbar=false;
            dialog.Loaded+=(_,_)=>{dialog.Secret.Password=group?"fixture-group-"+Guid.NewGuid().ToString("N"):"fixture-token";dialog.Submit.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));};
        }
#endif
        try{return dialog.ShowDialog()==true?dialog.Secret.Password.Trim():null;}
        finally{dialog.Secret.Clear();}
    }

    bool ConnectGroup(string provider,string group)
    {
        var secret=ReadSecret(ledger.GroupLabel(provider,group),"",true,false);
        if(secret==null)return false;
        var id=Guid.NewGuid().ToString("N");
        string? previous;
        try
        {
            StoreProtected(id,secret);
            previous=ledger.SetGroupKey(group,new(id,RemoteClient.MaskKey(secret)));
        }
        catch {File.Delete(KeyPath(id));throw;}
        if(previous!=null)File.Delete(KeyPath(previous));
        return true;
    }

    void StoreProtected(string id,string secret)
    {
        var bytes=Encoding.UTF8.GetBytes(secret);
        try
        {
            Rules.Require(bytes.Length>0);
            using var file=new FileStream(KeyPath(id),FileMode.CreateNew,FileAccess.Write,FileShare.None);
            file.Write(ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser));
            file.Flush(true);
        }
        finally{CryptographicOperations.ZeroMemory(bytes);}
    }
}
