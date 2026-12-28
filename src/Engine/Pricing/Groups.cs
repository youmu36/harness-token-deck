using static Deck.Rules;
namespace Deck;

public record PriceGroup(string Id, string Provider, string Name, string State="active");
public record GroupKey(string File, string Mask,string? Site=null);
public record KeyMatch(string? GroupId, long Modified,bool Conflict=false,string? Address=null,string? Reason=null,bool Retryable=false);

public sealed partial class Ledger
{
    static string? Address(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        Require(Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
            uri.UserInfo=="" && uri.Query=="" && uri.Fragment=="" && value.Length<=500,"请填写不含凭据和查询参数的完整网址");
        return value.Trim().TrimEnd('/');
    }
    Provider ActiveProvider(string id)
    {
        var p = Find<Provider>("providers", id);
        Require(p.State=="active","供应商已停用");
        return p;
    }
    public string ProviderCurrency(string id)
    {
        lock(gate)return ActiveProvider(id).Currency;
    }
    Edition ActiveEdition(string id)
    {
        var v=Find<Edition>("versions",id);
        ActiveProvider(v.Provider);
        Require(Find<PriceGroup>("price_groups", v.GroupId).State=="active","价格组已停用");
        return v;
    }
    Edition CurrentEdition(string id)
    {
        var v=ActiveEdition(id);
        Require(LatestId(v.GroupId)==id,"价格组已更新，请按当前报价重新选择或预览");
        return v;
    }
    public void Profile(string provider,string name) => Write(() =>
    {
        var p=ActiveProvider(provider) with {Name=Name(name)};
        Run("UPDATE providers SET data=$0 WHERE id=$1",Pack(p),provider);
        PricingChanged();
    });
    PriceGroup[] Groups(string? provider=null) =>
        Rows("SELECT data FROM price_groups WHERE $0 IS NULL OR provider=$0 ORDER BY rowid",provider)
            .Select(r=>Unpack<PriceGroup>(r[0])).ToArray();
    void SaveGroup(PriceGroup g) => Run("INSERT OR REPLACE INTO price_groups VALUES($0,$1,$2)",g.Id,g.Provider,Pack(g));
    GroupKey? SecretRef(string id) => One("SELECT v FROM config WHERE k=$0","group-key:"+id) is string json ? Unpack<GroupKey>(json) : null;
    public string GroupLabel(string provider,string id)
    {
        lock(gate)
        {
            var g=Find<PriceGroup>("price_groups",id);
            Require(g.Provider==provider && g.State=="active");
            return $"{ActiveProvider(provider).Name}  ·  {g.Name}";
        }
    }
    public string[] ChangeState(string provider,string? group,string state)
    {
        var remove=new List<string>();
        Write(()=>
        {
            Require(state is "active" or "archived" or "deleted");
            var p=Find<Provider>("providers",provider);
            var groups=Groups(provider);
            if(group==null)
            {
                Require(p.State!="deleted" && state!=p.State);
                Run("UPDATE providers SET data=$0 WHERE id=$1",Pack(p with { State=state }),provider);
                RemoveWebAccount(provider);
                if(state!="active")SuspendLink(provider);
                if (Remote(provider) is Binding b)
                {
                    if(b.KeyGroup==null)remove.Add(b.Id);
                    RevokeBinding(provider);
                }
            }
            else
            {
                ActiveProvider(provider);
                var g=groups.Single(x=>x.Id==group);
                Require(g.State!="deleted" && g.State!=state);
                if(state=="active") Require(!groups.Any(x=>x.State=="active" && x.Name==g.Name),"已有同名价格组，请先更名");
                SaveGroup(g with { State=state });
                groups=[g];
            }
            PricingChanged();
            InvalidateMatches();
            if (state=="active")
            {
                foreach(var g in groups.Where(x=>group!=null || x.State=="active"))
                    if(SecretRef(g.Id) is {} key)RequireUnique(g.Id,key);
                return;
            }
            if(group!=null && Remote(provider)?.KeyGroup==group)RevokeBinding(provider);
            if(group==null)
                foreach(var s in All.Where(s=>s.BalanceProvider==provider)) Put(s.Name,s with {BalanceProvider=null});
            foreach(var g in groups)
            {
                if(g.State=="active") Run("DELETE FROM config WHERE k=$0",FactorKey(provider,g.Name));
                if(state=="deleted" && SecretRef(g.Id) is GroupKey key)
                {
                    remove.Add(key.File);
                    Run("DELETE FROM config WHERE k=$0","group-key:"+g.Id);
                }
            }
            foreach(var source in All)
            {
                var routes=Routes(source.Name);
                bool Affected(ProviderRoute r)=>groups.Any(g=>g.Id==r.GroupId || g.Id==r.Matched);
                if(routes.Any(Affected))
                    Put(RouteKey(source.Name),routes.Select(r=>Affected(r)?new ProviderRoute(r.Tag,null,Now,null,"价格组已停用"):r).ToArray());
            }
            foreach(var s in All)
            {
                var remaining=(s.ManualGroups??[]).Except(groups.Select(g=>g.Id)).ToArray();
                if(remaining.Length==(s.ManualGroups?.Length??0))continue;
                if(s.AutoGroup)Put(s.Name,s with {ManualGroups=remaining});
                else SetManual(s,remaining,"已移除停用的价格组");
            }
        });
        ScheduleChanged?.Invoke();
        return remove.ToArray();
    }
    public void SelectBalanceProvider(string source,string? provider) => Write(()=>
    {
        var s=Get(source);
        Require(s.AutoGroup,"请先开启自动选组");
        if(provider!=null) ActiveProvider(provider);
        Require(s.Version==null || Version(s.Version).Provider==provider,"已识别价格组，余额跟随其供应商");
        Put(source,s with {BalanceProvider=provider});
    });
    void SelectVersion(Source s,string? version,long at)
    {
        if(version!=null) s=s with {BalanceProvider=Version(version).Provider};
        else if(!s.AutoGroup) s=s with {BalanceProvider=null};
        if(s.Version!=version)
        {
            Run("INSERT INTO switches VALUES($0,$1,$2)",s.Name,at,version);
            s=s with { Version=version, Revision=s.Revision+1 };
        }
        Put(s.Name,s);
    }
}
