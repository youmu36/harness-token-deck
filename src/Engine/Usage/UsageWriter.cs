using static Deck.FactPricing;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Globalization;
using Deck.Sources;
using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    void Record(Fact f) => Run("INSERT INTO facts(source,at,day,branch,model,provider,version,amount,data,settled) VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,$9)",
        f.Source, f.U.At, f.Day, f.Branch, f.U.Model, f.Provider, f.Version, f.Amount?.ToString(CultureInfo.InvariantCulture), Pack(f),f.Settled);

    internal int Commit(Source old, string path, Batch batch, bool history, string? target, Action<int>? checkpoint=null,
        HashSet<(string Provider,string Group)>? startedInRound=null,MatchRound? round=null)
    {
        int changed = 0; HashSet<(string Provider,string Group)> started=[];
        Dictionary<string,long> activity=[];
        if(!history && old.AutoGroup)
        {
            round??=BeginRound(old);
            if(round!=null)
            {
                CheckBatch(old,batch.Items,round);
                if(round.Stamp!=ConfigurationStamp?.Invoke(old) && BeginRound(old) is {} fresh)
                {
                    round=fresh with {Floor=round.Floor};
                    CheckBatch(old,batch.Items,round);
                }
            }
        }
        Write(() =>
        {
            var s = Get(old.Name);
            Require(s.Reviewed && (history || !s.Paused) && s.Since == old.Since && s.Root == old.Root, "来源状态已变化");
            (changed,s) = WriteUsage(s,batch,history,target,round,started,activity);
            if(activity.Count>0)RememberTrayActivity(activity.Select(x=>(x.Key,x.Value)));
            if(!history)
            {
                Run("INSERT OR REPLACE INTO checkpoints VALUES($0,$1,$2)",s.Name,path,Pack(batch.Cursor));
                if(s.Name!="Zcode")StoreStamp(s.Name,path,new(batch.Cursor.Identity,batch.Cursor.Modified,batch.Cursor.ObservedLength));
            }
            checkpoint?.Invoke(changed);
            if (changed > 0) Put(s.Name, s with { Revision = s.Revision + 1 });
        });
        if(startedInRound!=null)startedInRound.UnionWith(started);
        else if(!history)
        {
            foreach(var provider in started.Select(x=>x.Provider).Distinct())AccountStarted?.Invoke(provider);
            foreach(var item in started)SessionStarted?.Invoke(item.Provider,item.Group);
            if(changed>0)ActivityChanged?.Invoke();
        }
        return changed;
    }

    // Called inside Commit's write transaction, before advancing the matching cursor.
    (int Count,Source Current) WriteUsage(Source s,Batch batch,bool history,string? target,MatchRound? round,
        HashSet<(string Provider,string Group)> started,Dictionary<string,long> activity)
    {
        int changed=0;
        var modes=history?[]:Modes(s);
        var routes=round!=null && Current(round,s) && ConfigurationStamp?.Invoke(s)==round.Stamp?Routes(s.Name).ToDictionary(r=>r.Tag):null;
        bool routed=false;
        Dictionary<string,ProviderRoute>? resolved=routes!=null?new():null;
        var contributions=new Contributions();
        Dictionary<string,Edition> editions=[];
        Dictionary<string,string> currencies=[];
        Dictionary<string,string> modelNames=[];
        HashSet<string> discovered=[];
        int defaultOffset=Settings.Offset;
        bool zones=One("SELECT 1 FROM config WHERE k LIKE 'zone:%' LIMIT 1")!=null;
        foreach (var raw in batch.Items.OrderBy(x => x.At))
        {
            if (!raw.Tokens.Valid || (raw.At < s.Since) != history || raw.Started < s.Since && !history || raw.At > Now + 300000) continue;
            if(!modelNames.TryGetValue(raw.Model,out var name))modelNames[raw.Model]=name=ModelId(raw.Model);
            var u=raw.Model==name?raw:raw with {Model=name};
            var pair=s.Name=="Codex" && u.Turn!=null;
            if(pair && PairCodex(u,contributions)) continue;
            if (Run("INSERT OR IGNORE INTO seen VALUES($0,$1)", s.Name, u.Key) == 0) continue;
            if(discovered.Add(u.Model))DiscoverModel(u.Model);
            int offset=zones?OffsetAt(u.At,defaultOffset):defaultOffset;
            string day = Day(u.At, offset);
            string? session=null;
            long? branch = history ? null : Branch(s.Name,u,day,offset,out session);
            var mode=modes.LastOrDefault(m=>m.At<=u.At);
            bool automatic=mode?.Auto==true;
            string? version=target;
            if(automatic)
            {
                routed=true;
                version=round!=null && routes!=null && mode==modes.Last() && s.CheckedAt!=0?
                    RouteVersion(s,u,routes,round.Matches,round.Floor,round.At,mode!.At,editions,resolved!):null;
            }
            else if(!history)version=ManualVersion(s.Name,session!,u.At);
            var measured=EstimateTiming(s.Name,u,branch);
            var fact=new Fact(s.Name,measured,day,offset,branch,Classified:true);
            Edition? edition=null;
            if(version!=null)
            {
                if(!editions.TryGetValue(version,out edition))editions[version]=edition=Version(version);
                if(!currencies.TryGetValue(edition.Provider,out var unit))currencies[edition.Provider]=unit=Find<Provider>("providers",edition.Provider).Currency;
                fact=Price(fact,edition,unit);
            }
            if (!history && !automatic && u.Started is long start &&
                (start<mode?.At || ManualChanged(s.Name,session!,start,u.At)))
                fact = fact with { Amount = null, Parts = null };
            if (branch!=null && fact.Provider!=null && One("SELECT 1 FROM branches WHERE id=$0 AND number=1 AND first=$1",branch,u.At)!=null)
                started.Add((fact.Provider,edition!.Group));
            if(branch!=null && fact.Provider!=null)activity[fact.Provider]=u.At;
            fact=RouteMoney(fact,contributions);
            Record(fact);
            if(pair)
                Run("INSERT INTO codex_pairs VALUES(last_insert_rowid(),$0,$1,$2)",CodexSignature(u),u.Response==null?u.Key:null,u.Response);
            if(automatic && routes!=null && branch!=null)TrackMatch(round!,u,branch.Value,version);
            Contribute(fact,1,contributions); changed++;
        }
        FlushBatch(contributions);
        if(routed && routes?.Count>0)
        {
            Put(RouteKey(s.Name),routes.Values.ToArray());
            if(routes.Values.Any(r=>r.Tag!="" && r.Matched!=null))s=s with {GroupNotice=null};
        }
        return (changed,s);
    }
}
