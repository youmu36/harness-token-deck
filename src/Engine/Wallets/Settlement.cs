using static Deck.Rules;
using System.Globalization;

namespace Deck;

public sealed partial class Ledger
{
    // A late first request can correct the order of sessions that already have postings.
    Movement BranchLabel(Movement m)
    {
        if(m.Kind!="本地消费" || !m.Id.StartsWith("branch:") || !long.TryParse(m.Id.Split(':')[1],out var branch))return m;
        var note=One("""
            SELECT b.source || ' · ' || s.day || ' 会话 ' || s.serial || ' · 分支 ' || b.number
            FROM branches b JOIN session_numbers s USING(session) WHERE b.id=$0
            """,branch) as string;
        return note==null?m:m with {Note=note};
    }

    public void Flush()
    {
        lock(gate)
        {
            Write(()=>Settle());
            Run("PRAGMA wal_checkpoint(PASSIVE)");
        }
    }

    bool Settle()
    {
        var changed=false;
        long cutoff=Now-480000;
        foreach(var source in All.Where(s=>s.Reviewed && !s.Paused && !s.Behind))
        {
            // Batch whole branches. A long branch must not produce one posting per scan.
            foreach(var row in Rows("""
                SELECT b.id,b.number,b.last
                FROM branches b WHERE b.last<=$1 AND b.id IN(
                    SELECT DISTINCT branch FROM facts WHERE source=$0 AND branch IS NOT NULL AND settled=0 AND amount IS NOT NULL
                    UNION SELECT branch FROM frozen_pending WHERE source=$0)
                ORDER BY b.last,b.id LIMIT 64
                """,source.Name,cutoff))
            {
                var branch=(long)row[0]!;
                var postings=new Dictionary<(string Provider,string Period,string Day),(decimal Amount,long Last)>();
                foreach(var frozen in Rows("""
                    SELECT p.provider,p.id,f.day,f.amount,f.last FROM frozen_pending f JOIN wallet_period p ON p.id=f.period
                    WHERE f.source=$0 AND f.branch=$1 ORDER BY f.last DESC
                    """,source.Name,branch))
                    PostBranch(branch,(string)frozen[0]!, (string)frozen[1]!, (string)frozen[2]!,AmountValue(frozen[3]),(long)frozen[4]!);
                Run("DELETE FROM frozen_pending WHERE source=$0 AND branch=$1",source.Name,branch);
                long cursor=0;
                while(true)
                {
                    var facts=Rows("""
                        SELECT id,data FROM facts WHERE source=$0 AND branch=$1 AND settled=0 AND amount IS NOT NULL AND id>$2
                        ORDER BY id LIMIT 128
                        """,source.Name,row[0],cursor);
                    foreach(var item in facts)
                    {
                        var fact=Unpack<Fact>(item[1]);
                        var provider=fact.Provider!;
                        var key=(provider,fact.Period??Period(provider).Id,fact.Day);
                        var old=postings.GetValueOrDefault(key);
                        postings[key]=(old.Amount+fact.Amount!.Value,Math.Max(old.Last,fact.U.At));
                        cursor=(long)item[0]!;
                        Run("UPDATE facts SET settled=1,data=$0 WHERE id=$1",Pack(fact with {Settled=true}),cursor);
                    }
                    if(facts.Count<128)break;
                }
                foreach(var (key,posting) in postings.OrderByDescending(p=>p.Value.Last))
                    PostBranch(branch,key.Provider,key.Period,key.Day,posting.Amount,posting.Last);
                changed=true;
            }
        }
        return changed;
    }

    void MergePostings(long branch,long retired)
    {
        MergeFrozen(branch,retired);
        foreach(var row in Rows("SELECT data FROM movements WHERE id GLOB $0",$"branch:{retired}:*"))
        {
            var move=Unpack<Movement>(row[0]);
            var id=$"branch:{branch}:"+move.Id[($"branch:{retired}:").Length..];
            var amount=One("SELECT data FROM movements WHERE id=$0",id) is string json?Unpack<Movement>(json).Amount:0;
            if(move.Period!=null)SyncDayChanged(move.Period,move.Day);
            Run("DELETE FROM movements WHERE id=$0",move.Id);
            Run("DELETE FROM wallet_entry WHERE kind='movement' AND id=$0",move.Id);
            Move(move with { Id=id,Amount=amount+move.Amount });
        }
    }

    void PostCorrections(IEnumerable<Change> changes,Contributions batch)
    {
        var totals=new Dictionary<(string Provider,string Day,long Branch),decimal>();
        foreach(var change in changes.Where(c=>c.Before.Settled))
        {
            Add(change.Before,1);
            Add(change.After,-1);
        }
        void Add(Fact fact,int sign)
        {
            if(fact.Provider==null || fact.Amount==null || fact.Branch==null || !fact.Settled || !MutableDebit(fact,batch))return;
            var key=(fact.Provider,fact.Day,fact.Branch.Value);
            totals[key]=totals.GetValueOrDefault(key)+sign*fact.Amount.Value;
        }
        foreach(var (key,amount) in totals)
            if(amount!=0) Move(new(Id(),key.Provider,key.Day,"消费调整",amount,Note:"分支重算",At:Now));
    }
}
