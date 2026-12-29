using static Deck.Rules;
using System.Globalization;

namespace Deck;

internal record PeriodData(Wallet? Frozen=null,Reading? Last=null,RemotePeriod? Open=null,
    bool CreditChecked=false,bool SpendChecked=false,bool CounterInterrupted=false,LoginOrigin? Site=null,
    decimal PaymentRate=1,string? PaymentCurrency=null);
internal record WalletPeriod(string Id,string Provider,string Kind,long Start,long? End,string? Account,string Unit,
    int Offset,PeriodData Data,long Revision,long ReadingRevision,string Status,string? PaidUnit)
{
    public bool Remote=>Kind=="remote";
    public bool Replica=>Account?.StartsWith("replica:",StringComparison.Ordinal)==true;
}

public sealed partial class Ledger
{
    static string AmountText(decimal value)=>value.ToString(CultureInfo.InvariantCulture);
    static decimal AmountValue(object? raw)=>decimal.Parse((string)raw!,CultureInfo.InvariantCulture);

    void OpenLocal(Provider provider)
    {
        var id=Id();
        Run("INSERT INTO wallet_period VALUES($0,$1,'local',-1,NULL,NULL,$2,$3,$4)",
            id,provider.Id,provider.Currency,Settings.Offset,Pack(new PeriodData()));
        Run("INSERT INTO wallet_state VALUES($0,$1,1,0,'local',NULL,1)",provider.Id,id);
    }
    internal WalletPeriod Period(string provider,string? id=null)
    {
        lock(gate)
        {
            var row=Rows("""
                SELECT p.id,p.kind,p.startExclusive,p.endInclusive,p.accountRef,p.unit,p.offset,p.data,
                    s.revision,s.readingRevision,s.status,s.paidUnit
                FROM wallet_state s JOIN wallet_period p ON p.id=coalesce($1,s.activePeriod) AND p.provider=s.provider
                WHERE s.provider=$0
                """,provider,id).SingleOrDefault()??throw new InvalidDataException("钱包期间不存在");
            return new((string)row[0]!,provider,(string)row[1]!, (long)row[2]!, (long?)row[3],(string?)row[4],
                (string)row[5]!, (int)(long)row[6]!,Unpack<PeriodData>(row[7]),(long)row[8]!, (long)row[9]!,
                (string)row[10]!, (string?)row[11]);
        }
    }
    void RequireLocal(string provider)
    {
        Require(!Period(provider).Remote,"远程钱包只能核对到账或补增历史，余额由站点提供");
    }
    // New facts outside frozen reprice membership may arrive without changing its debit rules.
    long PolicyRevision(string provider)=>(long)One("SELECT policyRevision FROM wallet_state WHERE provider=$0",provider)!;
    void RevisePolicy(string provider)=>Run("UPDATE wallet_state SET policyRevision=policyRevision+1 WHERE provider=$0",provider);
    void Revise(string provider)
    {
        Run("UPDATE wallet_state SET revision=revision+1 WHERE provider=$0",provider);
        SyncWalletChanged(provider);
    }
    void TagEntry(string kind,string id,string provider,string day,long at,string? period=null)
    {
        Run("""
            INSERT INTO wallet_entry SELECT $0,$1,coalesce($5,activePeriod),$3,$4 FROM wallet_state WHERE provider=$2
            ON CONFLICT(kind,id) DO UPDATE SET day=excluded.day,at=excluded.at
            """,kind,id,provider,day,at,period);
    }
    bool CurrentEntry(string kind,string id,string provider)=>One("""
        SELECT 1 FROM wallet_state s JOIN wallet_entry e ON e.period=s.activePeriod
        WHERE s.provider=$0 AND e.kind=$1 AND e.id=$2
        """,provider,kind,id)!=null;
}
