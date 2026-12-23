using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    // This authorization never enters the balance scheduler.
    public const string WebKind="sub2api 网页";
    public Binding? WebAccount(string provider)
    {
        lock(gate)return One("SELECT v FROM config WHERE k=$0","web-factors:"+provider) is string data?Unpack<Binding>(data):null;
    }
    public Binding FactorSite(string provider)
    {
        lock(gate)return WebAccount(provider)??LookupSite(provider);
    }
    void RemoveFactorLinks(Binding account)
    {
        foreach(var link in Links().Where(x=>x.Provider==account.Provider && x.Binding==account.Id))
            Run("DELETE FROM config WHERE k=$0",FactorKey(account.Provider,link.Group));
    }
    void RemoveWebAccount(string provider)
    {
        if(WebAccount(provider) is not {} prior)return;
        RemoveFactorLinks(prior);
        Run("DELETE FROM config WHERE k=$0","web-factors:"+provider);
    }
    public void SetWebAccount(string provider,Binding? expected,Binding? next)=>Write(()=>
    {
        var p=ActiveProvider(provider);
        Require(expected==WebAccount(provider),"网页授权已更改，请重试");
        if(next!=null)
        {
            Require(next.Kind==WebKind && next.Provider==provider && next.Currency==p.Currency &&
                next.Address==Site("sub2api 账户",next.Address) && Guid.TryParseExact(next.Id,"N",out _) &&
                long.TryParse(next.User,out var user) && user>0 && next.KeyGroup==null);
            if(Remote(provider) is {} b)
                Require(b.Kind=="sub2api" && b.Address==next.Address,"网页倍率须与 sub2api 余额站点一致");
        }
        if(next!=null && expected!=null && SameAccount(expected,next))
        {
            foreach(var link in Links().Where(x=>x.Provider==provider && x.Binding==expected.Id))
                Put(FactorKey(provider,link.Group),link with {Binding=next.Id,Revision=Id(),Checked=0,Status="已重新登录，待核对"});
        }
        else RemoveWebAccount(provider);
        if(next!=null)Put("web-factors:"+provider,next);
        InvalidateMatches();
    },schedule:true);
}
