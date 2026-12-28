namespace Deck;

public sealed partial class Ledger
{
    // Owned exclusively by enabled sources. No watcher, worker, timer or credential is retained.
    internal sealed class Matcher
    {
        public long Observed;
        public Dictionary<string,(KeyMatch Result,long Checked)> Cache=[];
        public Dictionary<string,(string Session,string Tag,long Last)> Sessions=[];
        public string? Stamp;
    }
    internal sealed record MatchRound(Matcher Owner,long At,long Floor,long Revision,string? Stamp,bool Changed)
    {
        internal readonly Dictionary<string,KeyMatch> Matches=[];
    }
    Dictionary<string,Matcher>? matchers;
    internal int MatcherCount {get{lock(gate)return matchers?.Count??0;}}
    public Func<Source,string>? ConfigurationStamp {get;set;}
    void ReleaseMatcher(string name)
    {
        if(matchers?.Remove(name)==true && matchers.Count==0)matchers=null;
    }
    bool Current(MatchRound round,Source s)=>round.Revision==matchRevision && s.AutoGroup && s.Reviewed && !s.Paused &&
        matchers?.GetValueOrDefault(s.Name)==round.Owner;
    MatchRound? BeginRound(Source source)
    {
        lock(gate)
        {
            var s=Get(source.Name);
            if(!s.AutoGroup || s.Root!=source.Root || s.Since!=source.Since)return null;
            if(s.Paused || !s.Reviewed || !Deck.Sources.SourceCatalog.For(s.Name).Automatic || !CanMatch){Write(InvalidateMatches);return null;}
            var now=Now;
            matchers??=[];
            if(!matchers.TryGetValue(s.Name,out var owner))
                matchers[s.Name]=owner=new(){Observed=now};
            foreach(var entry in owner.Sessions.Where(x=>now-x.Value.Last>=3600000).ToArray())owner.Sessions.Remove(entry.Key);
            var stamp=ConfigurationStamp?.Invoke(s);
            bool changed=owner.Stamp!=stamp;
            if(changed || now<owner.Observed || now-owner.Observed>90000)owner.Cache.Clear();
            owner.Stamp=stamp;
            return new(owner,now,owner.Observed,matchRevision,stamp,changed);
        }
    }
    KeyMatch Lookup(Source s,string tag,MatchRound round,bool force=false)
    {
        lock(gate)
        {
            if(!Current(round,s) || tag==ProviderId.Invalid || round.Matches.Count>=257)return new(null,0,true);
            if(round.Matches.TryGetValue(tag,out var hit))return hit;
            if(!force && round.Owner.Cache.TryGetValue(tag,out var saved) && round.At-saved.Checked<300000)
                return round.Matches[tag]=saved.Result;
        }
        KeyMatch Read()
        {
            try
            {
                return tag.Length==0?s.Name is "Zcode" or "Claude Code"?new(null,0,Reason:"缺少请求级配置"):Identify?.Invoke(s)??new(null,0):
                    IdentifyProvider?.Invoke(s,tag)??new(null,0);
            }
            catch(IOException){return new(null,0,true,Reason:"配置文件暂时不可读，下次扫描重试",Retryable:true);}
            catch{return new(null,0,true,Reason:"无法核对来源配置");}
        }
        var match=Read();
        if(match.Retryable && round.Stamp==ConfigurationStamp?.Invoke(s))match=Read();
        lock(gate)
        {
            if(!Current(round,s) || round.Owner.Stamp!=round.Stamp)return new(null,0,true);
            match=match with {Address=null};
            if(round.Owner.Cache.Count>=257)round.Owner.Cache.Clear();
            // A failed refresh invalidates the old proof, even when file metadata is unchanged.
            if(match is {GroupId:not null,Conflict:false,Reason:null})round.Owner.Cache[tag]=(match,round.At);
            else round.Owner.Cache.Remove(tag);
            return round.Matches[tag]=match;
        }
    }
    void ReviewActive(Source s,MatchRound round)
    {
        string[] tags;
        lock(gate)
        {
            if(!Current(round,s))return;
            tags=round.Owner.Sessions.Values.Where(x=>round.At-x.Last<480000).Select(x=>x.Tag).Distinct().ToArray();
            foreach(var key in round.Owner.Cache.Keys.Where(k=>!tags.Contains(k)).ToArray())round.Owner.Cache.Remove(key);
        }
        foreach(var tag in tags)Lookup(s,tag,round);
    }
    void CheckBatch(Source s,List<Usage> items,MatchRound round)
    {
        foreach(var u in items)
        {
            if(u.At<s.Since)continue;
            var tag=u.ProviderTag??"";
            bool verify;
            lock(gate)
            {
                if(!Current(round,s))return;
                verify=!round.Owner.Sessions.TryGetValue(u.Session,out var prior) || prior.Tag!=tag || u.At-prior.Last>=480000;
            }
            Lookup(s,tag,round,verify);
        }
    }
    void TrackMatch(MatchRound round,Usage u,long branch,string? version)
    {
        var cache=round.Owner.Sessions;
        var tag=u.ProviderTag??"";
        if(u.At<=round.At && round.At-u.At<3600000 && cache.GetValueOrDefault(u.Session).Last<=u.At)
        {
            if(cache.Count>=512 && !cache.ContainsKey(u.Session))cache.Remove(cache.MinBy(x=>x.Value.Last).Key);
            var session=(string)One("SELECT session FROM branches WHERE id=$0",branch)!;
            cache[u.Session]=(session,tag,u.At);
        }
        if(version==null)return;
        // The saved fact identifies the verified version even if it is later repriced manually.
        Run("INSERT OR IGNORE INTO route_proof(fact,version,tag,verified) VALUES(last_insert_rowid(),$0,$1,$2)",version,tag,round.At);
    }
}
