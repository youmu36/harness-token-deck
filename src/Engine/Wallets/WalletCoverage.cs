using static Deck.Rules;

namespace Deck;

public record SupplementRecord(string Id,string Axis,long Through,decimal Delta,decimal Remaining,long CreatedAt);

public sealed partial class Ledger
{
    public SupplementRecord[] Supplements(string provider,int page=0)
    {
        lock(gate)return Rows("""
            SELECT id,axis,coveredThrough,delta,remaining,createdAt FROM wallet_supplement
            WHERE period=$0 ORDER BY rowid DESC LIMIT 25 OFFSET $1
            """,Period(provider).Id,Math.Max(0,page)*25L)
            .Select(r=>new SupplementRecord((string)r[0]!, (string)r[1]!, (long)r[2]!,
                AmountValue(r[3]),AmountValue(r[4]),(long)r[5]!)).ToArray();
    }

    static decimal NetExpense(Reconciliation entry)=>entry.Actual-entry.Refund;
    decimal CoveredExpense(string period,string id)=>StreamRows("""
        SELECT c.applied FROM wallet_coverage c JOIN wallet_supplement s ON s.id=c.supplement
        WHERE c.evidence=$0 AND s.period=$1 AND s.axis='spend'
        """,default,id,period).Sum(r=>AmountValue(r[0]));

    public record CoverageEntry(string Id,string Day,long At,decimal Available);
    public CoverageEntry[] CoverageEntries(string provider,string supplement,int page,CancellationToken cancel)
    {
        lock(gate)
        {
            var state=Period(provider);
            var row=Rows("SELECT axis,coveredThrough,createdAt FROM wallet_supplement WHERE id=$0 AND period=$1",
                supplement,state.Id).SingleOrDefault()??throw new InvalidDataException("补记已经失效");
            var credit=(string)row[0]! =="credit";
            return StreamRows("""
                SELECT e.id,e.day,e.at,m.data,a.data FROM wallet_entry e
                LEFT JOIN movements m ON e.kind='movement' AND m.id=e.id
                LEFT JOIN actuals a ON e.kind='actual' AND a.id=e.id
                WHERE e.kind=$0 AND e.period=$1 AND e.at>$2 AND e.at<=$3
                AND NOT EXISTS(SELECT 1 FROM wallet_coverage WHERE supplement=$4 AND evidence=e.id)
                ORDER BY e.at DESC,e.id
                """,cancel,credit?"movement":"actual",state.Id,state.Start,row[1],supplement)
                .Where(r=>r[3]!=null || r[4]!=null).Select(r=>
                {
                    var value=credit?Unpack<Movement>(r[3]).Credit:NetExpense(Unpack<Reconciliation>(r[4]));
                    var used=StreamRows("SELECT applied FROM wallet_coverage WHERE evidence=$0",cancel,r[0]).Sum(x=>AmountValue(x[0]));
                    return new CoverageEntry((string)r[0]!, (string)r[1]!, (long)r[2]!,value-used);
                }).Where(e=>e.Available>0).Skip(Math.Clamp(page,0,100000)*25).Take(25).ToArray();
        }
    }

    public void ConfirmCoverage(string provider,string supplement,string evidence,decimal amount,long expectedRevision)
    {
        Write(()=>
        {
            ActiveProvider(provider);
            var state=Period(provider);
            Require(state.Remote && !state.Replica && state.Revision==expectedRevision && amount>0,StaleWallet);
            var row=Rows("""
                SELECT axis,coveredThrough,remaining FROM wallet_supplement WHERE id=$0 AND period=$1
                """,supplement,state.Id).SingleOrDefault()??throw new InvalidDataException("补记与当前钱包不匹配");
            var credit=(string)row[0]! =="credit";
            var kind=credit?"movement":"actual";
            var remaining=AmountValue(row[2]);
            Require(amount<=remaining && One("""
                SELECT 1 FROM wallet_entry WHERE id=$0 AND kind=$1 AND period=$2 AND at>$3 AND at<=$4
                """,evidence,kind,state.Id,state.Start,row[1])!=null,"证据不在核对范围内或超过补记余额");
            var value=credit?Find<Movement>("movements",evidence).Credit:
                NetExpense(Find<Reconciliation>("actuals",evidence));
            var used=StreamRows("""
                SELECT c.applied FROM wallet_coverage c JOIN wallet_supplement s ON s.id=c.supplement
                WHERE c.evidence=$0 AND s.axis=$1 AND s.period=$2
                """,default,evidence,row[0],state.Id).Sum(r=>AmountValue(r[0]));
            Require(value-used>=amount,"已覆盖金额不能超过证据金额");
            Run("INSERT INTO wallet_coverage VALUES($0,$1,$2,$3)",supplement,evidence,AmountText(amount),state.Revision+1);
            Run("UPDATE wallet_supplement SET remaining=$0 WHERE id=$1",AmountText(remaining-amount),supplement);
            var day=credit?Find<Movement>("movements",evidence).Day:Find<Reconciliation>("actuals",evidence).Day;
            SaveDay(state.Id,day,DayOf(state.Id,day));
            Revise(provider);
        });
    }
}
