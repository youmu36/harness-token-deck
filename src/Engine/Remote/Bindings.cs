using static Deck.Rules;
using System.Globalization;
using System.Text.Json;

namespace Deck;

public sealed partial class Ledger
{
    public Binding? Remote(string provider)
    {
        lock(gate) return One("SELECT v FROM config WHERE k=$0","binding:"+provider) is string json?Unpack<Binding>(json):null;
    }
    public Binding[] Bindings()
    {
        lock(gate) return Rows("SELECT v FROM config WHERE k LIKE 'binding:%'").Select(r=>Unpack<Binding>(r[0])).ToArray();
    }
    public static string Site(string kind,string address)
    {
        if(kind=="DeepSeek") return "https://api.deepseek.com";
        Require(Uri.TryCreate(address,UriKind.Absolute,out var uri) && uri.Scheme=="https" && uri.UserInfo=="" &&
            uri.Query=="" && uri.Fragment=="" && (uri.AbsolutePath is "/" or "/v1" or "/v1/" ||
                kind is "sub2api" or "sub2api 账户" && uri.AbsolutePath is "/keys" or "/keys/"), "请填写 HTTPS 站点根地址，sub2api 也可填写 /keys 地址");
        return uri!.GetLeftPart(UriPartial.Authority);
    }
    public Binding Bind(string provider,string kind,string address,string? user,string? identity=null,string? keyGroup=null,string? expectedFile=null,string? confirmedSite=null,string? expectedBinding=null)
    {
        Binding? result=null;
        Write(()=>
        {
            var p=ActiveProvider(provider);
            Require(expectedBinding==null || (Remote(provider)?.Id??"")==expectedBinding,"绑定已改变，请重新登录");
            Require(kind is "New API" or "sub2api" or "sub2api 账户" or "DeepSeek");
            address=Site(kind,address);
            if(WebAccount(provider) is {} web)
                Require(kind=="sub2api" && web.Address==address,"更换站点或账户类型前，请先解除网页倍率授权");
            if(kind=="New API") Require(user is {Length:>0 and <=20} && user.All(char.IsAsciiDigit) && user.Any(c=>c!='0'),"请填写有效的用户 ID");
            Require(kind=="DeepSeek" || p.Currency=="USD","账户币种须为 USD");
            Require(identity==null || Guid.TryParseExact(identity,"N",out _));
            if(keyGroup!=null)
            {
                Require(kind is "sub2api" or "DeepSeek" && identity==null,"此接口需要独立账户授权");
                Require(confirmedSite==address,"请在授权窗口核对余额查询站点");
                ValidateReuse(p,keyGroup,expectedFile);
                var key=SecretRef(keyGroup)!;
                var pinned=key.Site??(Remote(provider) is {KeyGroup:{} prior,Address:var origin} && prior==keyGroup?origin:null);
                Require(pinned==null || pinned==address,"此密钥已授权给其他站点，请先重新绑定分组密钥");
                Put("group-key:"+keyGroup,key with {Site=address});
            }
            if(Remote(provider)!=null)RevokeBinding(provider);
            result=new(identity??Id(),provider,kind,address,kind=="New API"?user:null,p.Currency,KeyGroup:keyGroup);
            ForgetTraySlot(provider);
            Put("binding:"+provider,result);
            RememberTrayActivity([(provider,LatestUse(provider))]);
        });
        ScheduleChanged?.Invoke();
        return result!;
    }
    string ValidateReuse(Provider p,string group,string? expectedFile)
    {
        var g=Find<PriceGroup>("price_groups",group);
        Require(g.Provider==p.Id && g.State=="active" && p.State=="active","请选择本供应商的有效价格组");
        var key=SecretRef(group)??throw new InvalidDataException("请先为此价格组绑定密钥");
        Require(key.File==expectedFile,"分组密钥已变化，请重新确认");
        return key.File;
    }
    // Binding identity is independent from the protected file, including after reauthorisation.
    public string CredentialFile(Binding binding)
    {
        lock(gate)
        {
            var current=Remote(binding.Provider);
            Require(current!=null && current.Id==binding.Id && current.Kind==binding.Kind && current.Address==binding.Address &&
                current.KeyGroup==binding.KeyGroup && current.User==binding.User,"此远程授权已失效");
            if(binding.KeyGroup==null)return binding.Id;
            Require(binding.Kind is "DeepSeek" or "sub2api");
            var p=ActiveProvider(binding.Provider);
            var key=SecretRef(binding.KeyGroup);
            Require(key?.Site!=null ? key.Site==binding.Address : p.Api!=null && SameApi(p.Api,binding.Address),
                "余额站点已变化，请重新授权");
            return ValidateReuse(p,binding.KeyGroup,key?.File);
        }
    }
    void RevokeBinding(string provider)
    {
        if(Remote(provider) is {} old)RemoveFactorLinks(old);
        Run("DELETE FROM config WHERE k=$0","binding:"+provider);
        InvalidateMatches();
        ForgetTraySlot(provider);
    }
    public event Action? AuthorizationExpired;
    public void RevokeIfCurrent(Binding account)
    {
        bool removed=false;
        Write(()=>{if(Remote(account.Provider)?.Id==account.Id){RevokeBinding(account.Provider);removed=true;}},schedule:true);
        if(removed)AuthorizationExpired?.Invoke();
    }
    public void Unbind(string provider)
    {
        Write(()=>RevokeBinding(provider));
        ScheduleChanged?.Invoke();
    }
}
