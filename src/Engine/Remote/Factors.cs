using static Deck.Rules;
namespace Deck;

public record FactorLink(string Provider,string Group,string Binding,string Remote,bool Enabled,long Checked=0,string Status="待同步",string? GroupId=null,string? Revision=null,long? TokenId=null,string? TokenMask=null,
    long? RemoteId=null,decimal? VerifiedFactor=null,bool Blocked=false,long VerifiedAt=0);
public sealed partial class Ledger
{
    internal static string FactorKey(string provider,string group)=>"ratio:"+Pack(new[]{provider,group});
    public FactorLink[] Links()
    {
        lock(gate) return Rows("SELECT v FROM config WHERE k LIKE 'ratio:%'").Select(x=>Unpack<FactorLink>(x[0]))
            .Where(link=>FactorAccount(link)!=null).ToArray();
    }
    public Binding LookupSite(string provider)
    {
        lock(gate)
        {
            ActiveProvider(provider);
            var b=Remote(provider);
            Require(b?.Kind is "New API" or "sub2api 账户","请先绑定支持倍率的远程账户");
            return b!;
        }
    }
    // The website keeps its own login profile. This binding never enters the balance scheduler.
    internal Binding? FactorAccount(FactorLink link)
    {
        var account=Remote(link.Provider);
        if(account?.Id==link.Binding)return account;
        var web=WebAccount(link.Provider);
        return web?.Id==link.Binding?web:null;
    }
    static bool SameAccount(Binding a,Binding b)
    {
        static string? Owner(Binding b)=>b.User??b.Last?.AccountId?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return a.Id==b.Id || a.Address==b.Address && (a.Kind==b.Kind ||
            a.Kind is WebKind or "sub2api 账户" && b.Kind is WebKind or "sub2api 账户") &&
            Owner(a) is {} user && user==Owner(b);
    }
    static bool Occupied(FactorLink other,string name,long? id)=>other.RemoteId!=null && id!=null?other.RemoteId==id:other.Remote==name;
    internal bool Eligible(FactorLink link)=>!link.Blocked && link is {GroupId:not null,TokenId:>0,VerifiedFactor:>0 and <=10000}
        && SecretRef(link.GroupId)!=null && FactorAccount(link)?.Kind is "New API" or "sub2api 账户" or WebKind
        && Find<PriceGroup>("price_groups",link.GroupId) is {State:"active"} g && g.Provider==link.Provider
        && Find<Provider>("providers",g.Provider).State=="active";
    bool Candidate(string group)=>Links().Any(x=>x.GroupId==group && Eligible(x));
    public bool CanMatch {get{lock(gate)return Links().Any(Eligible);}}
    public record LinkTarget(string Provider,string Group,string Name,string Account,string File,string? Revision,string Edition);
    public LinkTarget Target(string provider,string id)
    {
        lock(gate)
        {
            var account=FactorSite(provider);
            var g=Find<PriceGroup>("price_groups",id);
            Require(g.Provider==provider && g.State=="active");
            var key=SecretRef(id)??throw new InvalidDataException("请先绑定本地调用密钥");
            var old=Links().SingleOrDefault(l=>l.GroupId==id);
            return new(provider,id,g.Name,account.Id,key.File,old?.Revision,LatestId(id)!);
        }
    }
    // The host supplies a fresh authenticated observation, never a group name from the WebView.
    public void LinkToken(LinkTarget expected,long tokenId,string? mask,SiteRatio reading,bool enabled,bool sync)=>Write(()=>
    {
        var (provider,id,group,account,_,_,_)=expected;
        Require(Target(provider,id)==expected,"账户、密钥或报价已变化，请重新读取");
        RequireUnique(id,SecretRef(id)!);
        Require(tokenId>0 && reading.Factor is >0 and <=10000 && reading.Group!="auto" && Name(reading.Group)==reading.Group);
        Require(mask==null || mask=="••••" || mask.Length==9 && mask[4]=='…');
        var site=FactorSite(provider);
        foreach(var l in Links().Where(l=>l.GroupId!=id && SameAccount(site,FactorAccount(l)!)))
            Require(l.TokenId!=tokenId && !Occupied(l,reading.Group,reading.Id),$"远程密钥或分组已由「{l.Group}」占用");
        var link=new FactorLink(provider,group,account,reading.Group,enabled,Now,sync||enabled?"已同步":"本地倍率",id,
            Id(),tokenId,mask,reading.Id,reading.Factor,false,Now);
        var prior=Links().SingleOrDefault(l=>l.GroupId==id);
        Put(FactorKey(provider,group),link);
        if(enabled || sync)Follow(link,reading.Factor);
        if(prior?.TokenId!=tokenId || prior.Blocked)InvalidateMatches();
        Run("DELETE FROM config WHERE k=$0","review-link:"+id);
    },schedule:true);
    public void PauseFactor(string provider,string id)=>Write(()=>
    {
        var target=Target(provider,id);
        var link=Links().Single(l=>l.GroupId==id);
        Put(FactorKey(provider,target.Name),link with {Enabled=false,Revision=Id(),Status=link.Blocked?link.Status:"本地倍率"});
    },schedule:true);
    public void ClearFactor(string provider,string group)=>Write(()=>
    {
        ActiveProvider(provider);
        Run("DELETE FROM config WHERE k=$0",FactorKey(provider,group));
        InvalidateMatches();
    },schedule:true);
    internal bool GroupActive(string provider,string group)
    {
        lock(gate)
        {
            var id=Groups(provider).SingleOrDefault(g=>g.Name==group && g.State=="active")?.Id;
            return id!=null && One("""
                SELECT 1 FROM facts f JOIN price_history h ON f.version=h.version
                WHERE f.provider=$0 AND f.branch IS NOT NULL AND f.at>$1 AND h.group_id=$2 LIMIT 1
                """,provider,Now-480000,id)!=null;
        }
    }
    internal void Apply(FactorLink link,SiteRatio? reading,string? error)=>Write(()=>
    {
        var key=FactorKey(link.Provider,link.Group);
        if(One("SELECT v FROM config WHERE k=$0",key) is not string json || Unpack<FactorLink>(json)!=link || FactorAccount(link)==null) return;
        if(link.TokenId==null || link.GroupId==null || SecretRef(link.GroupId)==null)return;
        var other=reading==null?null:Links().FirstOrDefault(x=>x.GroupId!=link.GroupId && SameAccount(FactorAccount(x)!,FactorAccount(link)!) &&
            Occupied(x,reading.Group,reading.Id));
        if(other!=null || reading==null || reading.Factor is <=0 or >10000 || reading.Group=="auto")
        {
            bool blocked=other!=null || reading!=null || error is "密钥已失效或不再使用固定分组" or "密钥掩码已变化，请重新关联"
                or "网页账户已变化，请重新登录" or "密钥编号不符，请重新关联" or "当前账户没有密钥，请先在站点创建并分组"
                or "未找到对应的固定倍率分组" or "没有可用的固定倍率" or "没有唯一的固定分组倍率，峰谷价请手动填写" or "站点返回 HTTP 404";
            var status=other!=null?$"远程换组冲突，已由「{other.Group}」占用":error??"倍率无效";
            Put(key,link with {Checked=Now,Status=status+"，保留原价",Blocked=blocked||link.Blocked,Enabled=!blocked&&link.Enabled});
            if(blocked)InvalidateMatches();
            return;
        }
        Put(key,link with {Checked=Now,Remote=reading.Group,RemoteId=reading.Id,VerifiedFactor=reading.Factor,VerifiedAt=Now,Blocked=false,Status="已同步"});
        Follow(link,reading.Factor);
    },schedule:true);
    void Follow(FactorLink link,decimal factor)
    {
        var group=Groups(link.Provider).SingleOrDefault(g=>g.Name==link.Group && g.State=="active");
        Require(group!=null && group.Id==link.GroupId,"价格组已变化");
        var latest=Version(LatestId(group!.Id)!);
        if(latest.Factor==factor) return;
        var updated=latest with {Id=Id(),Number=latest.Number+1,At=Now,Factor=factor};
        StoreEdition(updated);
    }
}
