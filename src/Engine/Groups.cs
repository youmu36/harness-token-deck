using static Deck.Rules;
namespace Deck;

public record PriceGroup(string Id, string Provider, string Name, string State="active");
public record GroupKey(string File, string Mask,string? Site=null);
public record KeyMatch(string? GroupId, long Modified,bool Conflict=false,string? Address=null,string? Reason=null);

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
    public string? SetGroupKey(string id,GroupKey? key)
    {
        string? old=null;
        Write(()=>
        {
            var group=Find<PriceGroup>("price_groups",id);
            ActiveProvider(group.Provider);
            Require(group.State=="active");
            old=SecretRef(id)?.File;
            if(key!=null)RequireUnique(id,key);
            if(Remote(group.Provider)?.KeyGroup==id)RevokeBinding(group.Provider);
            // A replacement key can represent another remote group.
            var link=Links().SingleOrDefault(l=>l.Provider==group.Provider && l.Group==group.Name && l.TokenId!=null);
            if(link!=null)Run("DELETE FROM config WHERE k=$0",FactorKey(group.Provider,group.Name));
            if (key==null) Run("DELETE FROM config WHERE k=$0","group-key:"+id);
            else Put("group-key:"+id,key);
            InvalidateMatches();
        });
        ScheduleChanged?.Invoke();
        return old;
    }
    // Compare within the same write transaction as the edit. No secret or derived identifier is persisted.
    readonly Func<string,string>? unlockKey;
    void RequireUnique(string id,GroupKey key)
    {
        var raw=unlockKey?.Invoke(key.File)??key.File;
        Require(!string.IsNullOrWhiteSpace(raw) && !raw.Contains("...") && raw.IndexOfAny(['…','•','*'])<0,"请填写完整调用密钥");
        foreach(var other in MatchCandidates().Where(x=>x.Group!=id))
            if((unlockKey?.Invoke(other.File)??other.File)==raw)
                throw new InvalidDataException($"调用密钥已由「{Find<PriceGroup>("price_groups",other.Group).Name}」使用");
    }
    public (string Group,string File)[] MatchCandidates()
    {
        lock(gate)return StreamRows("""
            SELECT g.data,c.v,p.data FROM price_groups g JOIN config c ON c.k='group-key:'||g.id
            JOIN providers p ON p.id=g.provider
            """,default).Select(r=>(Group:Unpack<PriceGroup>(r[0]),Key:Unpack<GroupKey>(r[1]),Provider:Unpack<Provider>(r[2])))
            .Where(x=>x.Group.State=="active" && x.Provider.State=="active").Select(x=>(x.Group.Id,x.Key.File)).ToArray();
    }

    public KeyMatch MatchKey(string key,string? api,Func<string,string> unlock)
    {
        if(string.IsNullOrWhiteSpace(key) || key.Contains('…') || key.Contains('•') || key.Contains('*'))
            return new(null,0,true,Reason:"需要完整的调用密钥");
        (string Group,string File)[] candidates;
        lock(gate)candidates=Links().Where(Eligible).Select(l=>(Group:l.GroupId!,File:SecretRef(l.GroupId!)!.File)).ToArray();
        if(candidates.Length==0)return new(null,0,true,Reason:"请先在价格组绑定调用密钥");
        string? match=null;
        foreach(var item in candidates)
        {
            if(unlock(item.File)!=key)continue;
            if(match!=null)return new(null,0,true,Reason:"多个价格组使用同一密钥");
            match=item.Group;
        }
        if(match==null)return new(null,0,true,Reason:"未找到使用这把密钥的价格组");
        return new(match,0);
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

    // Secrets stay in the host. Only the matched identifier and evidence time enter the ledger.
    public Func<Source,KeyMatch>? Identify { get; set; }
    public void Automatic(string name,bool enabled)
    {
        Write(()=>
        {
            var s=Get(name);
            Require(!enabled || s.Reviewed && !s.Paused,"请先启用来源");
            Require(!enabled || Deck.Sources.SourceCatalog.For(name).Automatic && CanMatch,"此来源需有关联有效远程密钥的价格组");
            if(enabled==s.AutoGroup)return;
            matchRevision++;
            if(enabled)FindReferenceConflicts(s);
            ModeChanged(s,enabled);
            ResetEvidence(s);
            if(enabled)
            {
                ClearAssignments(name,[]);
                SelectVersion(s with {AutoGroup=true,GroupNotice=null,CheckedAt=0,BalanceProvider=null,Revision=s.Revision+1},null,Now);
            }
            else SetManual(s,s.ManualGroups??[]);
        });
        if(enabled && Get(name) is {} active && BeginRound(active) is {} round)ResolveGroup(active,round);
    }
    long matchRevision;
    void ResetEvidence(Source source)
    {
        ReleaseMatcher(source.Name);
        var routes=Routes(source.Name);
        if(routes.Length>0)Put(RouteKey(source.Name),routes.Select(x=>
            new ProviderRoute(x.Tag,x.GroupId,Now,Notice:"等待重新识别",Until:Now,
                Pending:true,Previous:x.EvidenceGroup==null?x.Previous:new(x.EvidenceGroup,x.Modified,x.Since,Now))).ToArray());
    }
    void InvalidateMatches()
    {
        matchRevision++;
        foreach(var source in All.Where(s=>s.AutoGroup))
        {
            ResetEvidence(source);
            bool keep=source.Reviewed && !source.Paused && Deck.Sources.SourceCatalog.For(source.Name).Automatic && CanMatch;
            if(!keep)ModeChanged(source,false);
            SelectVersion(source with {AutoGroup=keep,ManualGroups=keep?source.ManualGroups:[],CheckedAt=0,BalanceProvider=null,Revision=source.Revision+1,
                GroupNotice=keep?"配置已变化，等待重新识别":"关联失效，请手动选组"},null,Now);
        }
    }
    KeyMatch ResolveGroup(Source previous,MatchRound round)
    {
        KeyMatch match;
        long revision=Interlocked.Read(ref matchRevision);
        try {match=previous.Name is "Zcode" or "Claude Code"?new(null,0):Lookup(previous,"",round); }
        catch {match=new(null,0,true,Reason:"无法读取来源配置");}
        Write(()=>
        {
            var s=Get(previous.Name);
            if(!s.AutoGroup || s.Paused || !s.Reviewed || s.Revision!=previous.Revision || s.Since!=previous.Since || s.Root!=previous.Root || revision!=matchRevision)
            {
                match=new(null,0,true,Reason:"识别时配置已变化");
                return;
            }
            var now=Now;
            var previousCheck=round.Floor;
            if(!Current(round,s) || ConfigurationStamp?.Invoke(s)!=round.Stamp)return;
            round.Owner.Observed=now;
            string? version=null,notice=null;
            if(s.Name is not ("Zcode" or "Claude Code"))
            {
                var routes=Routes(s.Name).ToDictionary(x=>x.Tag);
                var prior=routes.GetValueOrDefault("");
                var route=Evidence(s,"",match,prior,previousCheck,now);
                if(route.Matched!=null)version=LatestId(route.Matched);
                notice=route.Notice;
                // A stale default must not hide an independently verified named request.
                if(version==null && routes.Values.Any(x=>x.Tag!="" && x.Matched!=null && x.Notice==null))notice=null;
                if(prior!=null && route.EvidenceGroup!=null && prior.EvidenceGroup==route.EvidenceGroup &&
                    prior.Since==route.Since && prior.Modified==route.Modified && prior.Notice!=null)
                    route=prior;
                if(prior!=route)
                {
                    routes[""]=route;
                    Put(RouteKey(s.Name),routes.Values.ToArray());
                    s=s with {Revision=s.Revision+1};
                }
            }
            if(s.Revision!=previous.Revision || s.CheckedAt==0 || s.Version!=version || s.GroupNotice!=notice)
                SelectVersion(s with {CheckedAt=now,GroupNotice=notice},version,now);
        });
        return match;
    }
}
