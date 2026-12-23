using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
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
}
