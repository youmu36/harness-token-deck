namespace Deck;

public sealed partial class Ledger
{
    // Freeze the remaining obligation separately from the repriceable usage facts.
    void FreezePending(WalletPeriod period)
    {
        var frozen=new Dictionary<(string Source,long Branch,string Day),(decimal Amount,long Last)>();
        while(true)
        {
            var rows=Rows("""
                SELECT id,data FROM facts WHERE provider=$0 AND settled=0 AND branch IS NOT NULL
                AND amount IS NOT NULL LIMIT 128
                """,period.Provider);
            foreach(var row in rows)
            {
                var f=Unpack<Fact>(row[1]);
                var key=(f.Source,f.Branch!.Value,f.Day);
                var old=frozen.GetValueOrDefault(key);
                frozen[key]=(old.Amount+f.Amount!.Value,Math.Max(old.Last,f.U.At));
                Run("UPDATE facts SET settled=1,data=$0 WHERE id=$1",Pack(f with {Settled=true}),row[0]);
            }
            if(rows.Count<128)break;
        }
        foreach(var (key,value) in frozen)
            Run("INSERT INTO frozen_pending VALUES($0,$1,$2,$3,$4,$5)",period.Id,key.Source,key.Branch,key.Day,
                AmountText(value.Amount),value.Last);
    }

    void PostBranch(long branch,string provider,string period,string day,decimal debit,long last)
    {
        var key=$"branch:{branch}:{period}:{provider}";
        var previous=One("SELECT data FROM movements WHERE id=$0",key) is string json?Unpack<Movement>(json):null;
        var amount=(previous?.Amount??0)-debit;
        if(amount!=0)Move(BranchLabel(new(key,provider,previous?.Day??day,"本地消费",amount,
            At:Math.Max(previous?.At??0,last),Period:period)));
        var d=DayOf(period,day);
        SaveDay(period,day,d with {Pending=d.Pending-debit});
        if(Period(provider).Id==period)Revise(provider);
    }

    void MergeFrozen(long branch,long retired)
    {
        foreach(var row in Rows("SELECT period,source,day,amount,last FROM frozen_pending WHERE branch=$0",retired))
        {
            var old=One("SELECT amount FROM frozen_pending WHERE period=$0 AND source=$1 AND branch=$2 AND day=$3",
                row[0],row[1],branch,row[2]);
            var amount=AmountValue(row[3])+(old==null?0:AmountValue(old));
            Run("""
                INSERT INTO frozen_pending VALUES($0,$1,$2,$3,$4,$5) ON CONFLICT(period,source,branch,day)
                DO UPDATE SET amount=excluded.amount,last=max(last,excluded.last)
                """,row[0],row[1],branch,row[2],AmountText(amount),row[4]);
        }
        Run("DELETE FROM frozen_pending WHERE branch=$0",retired);
    }
}
