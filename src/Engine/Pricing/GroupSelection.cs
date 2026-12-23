using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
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
