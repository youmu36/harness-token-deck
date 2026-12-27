namespace Deck;

public sealed partial class Ledger
{
    // Query-only projection. A downloaded balance must never enter the local observation stream.
    (decimal Balance,long At,string Source) ReplicaReading(WalletPeriod period)
    {
        var original=period.Data.Last!;
        if(syncSpace==null)return (original.Balance,original.At,"云端只读副本 · 已断开");
        var rows=StreamRows("""
            SELECT p.data FROM sync_peer_state p JOIN sync_link l USING(space,wallet)
            WHERE p.space=$0 AND l.localPeriod=$1 AND NOT EXISTS(
                SELECT 1 FROM sync_retired t WHERE t.space=p.space AND t.device=p.device AND t.lineage=p.lineage)
            """,default,syncSpace,period.Id);
        var states=rows.Select(r=>Unpack<CloudWallet>(r[0])).Where(w=>"replica:"+w.AccountRef==period.Account);
        var latest=RemoteDays.Latest(states);
        if(latest.Reading is {Balance:decimal value} found && found.ObservedAt>=original.At)
            return (value,found.ObservedAt,latest.Conflict?"云端只读副本 · 待核对":"云端只读副本");
        return (original.Balance,original.At,latest.Conflict?"云端只读副本 · 待核对":"云端只读副本 · 初始快照");
    }

    DeviceSummary? ReplicaTotals(WalletPeriod p,CancellationToken cancel)
    {
        if(syncSpace==null || One("SELECT 1 FROM sync_link WHERE space=$0 AND localPeriod=$1",syncSpace,p.Id)==null)
            return null;
        return ReadDevices(p.Provider,null,null,null,cancel,replicaOnly:true);
    }

    static Wallet ReplicaWallet(DeviceSummary view,Wallet fallback,decimal balance)
    {
        var credit=view.TotalCredit??view.Credit;
        var spent=view.TotalSpent??view.Actual??0;
        return new(0,credit-view.Credit,spent-(view.Actual??0),view.Credit,view.Gift,view.Actual??0,
            Missing:fallback.Missing,ObservedBalance:balance);
    }
}
