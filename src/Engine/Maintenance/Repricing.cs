using static Deck.FactPricing;
using static Deck.Rules;
using Deck.Sources;
using Microsoft.Data.Sqlite;

namespace Deck;

public record Scope(string Source, string Target, long[]? Branches = null, long? From = null, long? Until = null, string? Missing = null, string? Reason = null,bool VerifiedOnly=false,string? Session=null);
public record Impact(string? Provider, string? Version, string? Currency, int Count, decimal? Before, decimal After, decimal WalletDelta, string? Group=null, decimal? Factor=null);
public record Preview(string Id, Scope Scope, int Count, int Skipped, Impact[] Impacts, int MissingPrice=0);
internal record Change(long Id, Fact Before, Fact After);

public sealed partial class Ledger
{
    sealed record Draft(Preview Info,long Revision,string? OldestDay,Dictionary<string,long> WalletRevisions);
    const string DraftKey="draft:reprice";

    Edition ValidateScope(Scope scope)
    {
        var source=Get(scope.Source);
        var edition=scope.VerifiedOnly?ActiveEdition(scope.Target):CurrentEdition(scope.Target);
        if(scope.VerifiedOnly)
            Require(source.AutoGroup && Candidate(edition.GroupId) && scope.Branches?.Length==1 && scope.Missing==null,"自动证据或关联已失效");
        if(scope.Session!=null)Require(scope.Missing==null,"请选择时间或分支范围");
        Require((scope.Reason?.Length ?? 0) <= 256);
        if (scope.Branches != null)
        {
            Require(scope.Branches.Length is > 0 and <= 500);
            foreach (var b in scope.Branches)
                Require(One("SELECT 1 FROM branches WHERE id=$0 AND source=$1 AND day BETWEEN $2 AND $3", b, scope.Source, DayAgo(6), DayAgo(0)) != null, "分支不在七天范围内");
        }
        else if (scope.Missing == null)
            Require(scope.From % 60000 == 0 && scope.Until % 60000 == 0 && scope.From >= Now - 86400000 && scope.Until <= Now && scope.From < scope.Until,
                "请选择近 24 小时内的完整分钟");
        return edition;
    }

    public record Suggestion(long Branch,string Session,long Slot,long Start,long End,string Target,string Group,decimal Factor,long Count);
    public Suggestion[] Suggestions(string source,CancellationToken cancel=default)
    {
        lock(gate)
        {
            if(!Get(source).AutoGroup)return [];
            return StreamRows("""
                SELECT b.id,b.session,s.serial,min(f.at),max(f.at),r.version,count(*)
                FROM branches b JOIN facts f ON f.branch=b.id JOIN session_numbers s USING(session)
                JOIN route_proof r ON r.fact=f.id JOIN price_history h ON h.version=r.version
                LEFT JOIN price_history old ON old.version=f.version
                WHERE b.source=$0 AND b.day BETWEEN $1 AND $2 AND h.group_id IS NOT old.group_id
                GROUP BY b.id,r.version ORDER BY max(f.at) DESC LIMIT 25
                """,cancel,source,DayAgo(6),DayAgo(0)).Select(row=>
                {
                    var v=Version((string)row[5]!);
                    return new Suggestion((long)row[0]!, (string)row[1]!, (long)row[2]!, (long)row[3]!, (long)row[4]!,
                        v.Id,v.GroupId,v.Factor,(long)row[6]!);
                }).Where(x=>Candidate(x.Group)).ToArray();
        }
    }

    // Only a small summary crosses the bridge. SQLite owns the exact, frozen before-images.
    Draft? ReadDraft()=>One("SELECT v FROM config WHERE k=$0",DraftKey) is string data?Unpack<Draft>(data):null;
    bool Intact(Preview p)=>ReadDraft()?.WalletRevisions?.All(r=>PolicyRevision(r.Key)==r.Value)==true && One("""
        SELECT 1 FROM reprice_members m LEFT JOIN facts f ON f.id=m.id
        WHERE f.data IS NULL OR f.data<>m.original LIMIT 1
        """)==null && (long)One("SELECT count(*) FROM reprice_members")! == p.Count;
    void ClearDraft()=>Run("DELETE FROM reprice_members; DELETE FROM config WHERE k=$0",DraftKey);
    public void DiscardPreview(string id)=>Write(()=>{if(ReadDraft()?.Info.Id==id)ClearDraft();});
    public Preview? PendingPreview()
    {
        lock(gate)
        {
            var p=ReadDraft()?.Info;
            if(p==null)return null;
            try { ValidateScope(p.Scope); if(Intact(p))return p; }
            catch(InvalidDataException) { }
            Write(ClearDraft);
            return null;
        }
    }
    sealed class ImpactTotals
    {
        public int Count;
        public decimal? Before=0;
        public decimal After,Wallet;
    }
    public Preview Preview(Scope scope)
    {
        Preview? result=null;
        Write(()=>
        {
            var target=ValidateScope(scope);
            long revision=Get(scope.Source).Revision;
            var batch=new Contributions();
            if(ReadDraft() is { } old && old.Revision==revision && Pack(old.Info.Scope)==Pack(scope) && Intact(old.Info))
            {
                result=old.Info with {Id=Id()};
                Put(DraftKey,old with {Info=result});
                return;
            }
            ClearDraft();
            var currency=ActiveProvider(target.Provider).Currency;
            string filter = scope.Branches != null ? $"branch IN ({string.Join(',', scope.Branches)})" :
                scope.Missing != null ? "model=$1 AND amount IS NULL" : "at >= $1 AND at < $2";
            if(scope.Session!=null)filter+=" AND branch IN (SELECT id FROM branches WHERE session=$3)";
            if(scope.VerifiedOnly)filter+="""
                 AND EXISTS(SELECT 1 FROM route_proof r JOIN price_history p ON p.version=r.version
                    LEFT JOIN price_history original ON original.version=facts.version
                    WHERE r.fact=facts.id AND r.version=$4 AND p.group_id IS NOT original.group_id)
                """;
            int rows=0,count=0,missing=0;
            string? oldest=null;
            decimal total=0,wallet=0;
            Dictionary<(string? Provider,string? Version,string? Currency),ImpactTotals> groups=[];
            using var save=Cmd("INSERT INTO reprice_members SELECT id,data FROM facts WHERE id=$0",0);
            save.Prepare();
            foreach(var row in StreamRows($"SELECT id,data FROM facts WHERE source=$0 AND {filter} LIMIT 5001",default,
                scope.Source,(object?)scope.Missing??scope.From,scope.Until,scope.Session,scope.Target))
            {
                Require(++rows<=5000,"请缩小范围，每次最多 5000 笔");
                var f=Unpack<Fact>(row[1]);
                var next=RouteMoney(Price(f,target,currency),batch);
                if(next.Amount is not decimal value){missing++;continue;}
                if(next.Version==f.Version && next.Amount==f.Amount)continue;
                if(oldest==null || string.CompareOrdinal(f.Day,oldest)<0)oldest=f.Day;
                save.Parameters[0].Value=row[0];
                save.ExecuteNonQuery();
                var key=(f.Provider,f.Version,f.Currency);
                if(!groups.TryGetValue(key,out var g))groups[key]=g=new();
                g.Count++; g.Before+=f.Amount; g.After+=value;
                count++; total+=value;
                if(f.Provider!=null)RoutePeriod(f.Provider,batch);
                if(MutableDebit(f,batch))g.Wallet+=f.Amount??0;
                if(MutableDebit(next,batch))wallet-=value;
            }
            List<Impact> impacts=[];
            foreach(var (key,g) in groups)
            {
                var v=key.Version==null?null:Version(key.Version);
                impacts.Add(new(key.Provider,key.Version,key.Currency,g.Count,g.Before,g.After,g.Wallet,v?.Group,v?.Factor));
            }
            if(count>0)impacts.Add(new(target.Provider,target.Id,currency,count,null,total,wallet,target.Group,target.Factor));
            result=new Preview(Id(),scope,count,rows-count,impacts.ToArray(),missing);
            if(count>0)Put(DraftKey,new Draft(result,revision,oldest,batch.Periods.Keys.ToDictionary(x=>x,PolicyRevision)));
        });
        return result!;
    }
    public Preview Confirm(string id)
    {
        Preview? result = null;
        Write(() =>
        {
            if (One("SELECT data FROM audit WHERE id=$0", id) is string data) { result = Unpack<Preview>(data); return; }
            var p=ReadDraft()?.Info??throw new InvalidDataException("预览已失效");
            Require(p.Id==id && p.Count>0,"预览已失效");
            var target=ValidateScope(p.Scope);
            var currency=ActiveProvider(target.Provider).Currency;
            Require(Intact(p),"账目已变化，请重新预览");
            var contributions=new Contributions();
            IEnumerable<Change> ApplyChanges()
            {
                foreach(var row in StreamRows("SELECT id,original FROM reprice_members",default))
                {
                    var fact=Unpack<Fact>(row[1]);
                    var posted=fact.Settled && MutableDebit(fact,contributions);
                    var next=RouteMoney(Price(fact,target,currency),contributions,posted) with {Revision=fact.Revision+1};
                    var data=Pack(next);
                    Contribute(fact,-1,contributions); Contribute(next,1,contributions);
                    Run("UPDATE facts SET provider=$0,version=$1,amount=$2,data=$3,settled=$5 WHERE id=$4",next.Provider,next.Version,
                        next.Amount!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),data,row[0],next.Settled);
                    Run("INSERT INTO changes VALUES($0,$1,$2,$3)",id,row[0],row[1],data);
                    yield return new((long)row[0]!,fact,next);
                }
            }
            PostCorrections(ApplyChanges(),contributions);
            FlushBatch(contributions);
            charts.Remove(p.Scope.Source);
            summaries.Remove(p.Scope.Source);
            var source = Get(p.Scope.Source); Put(source.Name, source with { Revision = source.Revision + 1 });
            Run("INSERT INTO audit VALUES($0,$1)", id, Pack(p)); result = p;
            ClearDraft();
        });
        return result!;
    }
}
