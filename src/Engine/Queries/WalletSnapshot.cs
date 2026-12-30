using static Deck.Rules;

namespace Deck;

public record PeriodOption(string Id,string Mode,long Start,long? End,decimal? ClosingBalance);
public record WalletSnapshot(string ProviderId,string PeriodId,string Mode,string Status,long Revision,
    decimal Balance,long? ObservedAt,long Cutoff,bool CreditPending,bool SpendPending,string? PaidUnit,
    Wallet Wallet,PeriodOption[] Periods,decimal Pending,decimal? Estimate,decimal? Actual,decimal? Difference,
    string Basis,Dictionary<string,decimal> PaidByUnit,ReceiptStatus? Receipts,bool Linked=false,
    string? CalibrationDay=null,decimal Recalculated=0,int Conflicts=0,int PartialDays=0,
    bool CreditConflict=false,bool SpendConflict=false,bool SyncPending=false,decimal PaymentRate=1,string? PaymentCurrency=null,bool Modern=false);

public sealed partial class Ledger
{
    sealed record RemoteTotals(long Revision,decimal PastCredit,decimal PastSpent,decimal TotalCredit,
        decimal TotalSpent,decimal Gift,long Missing,decimal? Estimate,Dictionary<string,decimal> Paid);
    readonly Dictionary<string,RemoteTotals> walletTotals=[];

    RemoteTotals ReadTotals(WalletPeriod state,CancellationToken cancel)
    {
        if(walletTotals.TryGetValue(state.Id,out var cached) && cached.Revision==state.Revision)return cached;
        long missing=0;
        decimal gifts=0;
        decimal? estimate=null;
        var paid=new Dictionary<string,decimal>();
        foreach(var row in StreamRows("SELECT data FROM wallet_day WHERE period=$0",cancel,state.Id))
        {
            var d=Unpack<WalletDay>(row[0]);
            missing+=d.Missing;
            if(d.Requests>d.Missing)estimate=(estimate??0)+d.Estimate;
            gifts+=d.Gift;
            if(d.Paid!=null)foreach(var (unit,value) in d.Paid)paid[unit]=paid.GetValueOrDefault(unit)+value;
        }
        var through=state.End??long.MaxValue-1;
        var totals=new RemoteTotals(state.Revision,PastAmount(state,"credit"),PastAmount(state,"spend"),
            AxisTotal(state,"credit",through),AxisTotal(state,"spend",through),gifts,missing,estimate,paid);
        if(walletTotals.Count>=24)walletTotals.Remove(walletTotals.Keys.First());
        return walletTotals[state.Id]=totals;
    }

    Wallet DisplayWallet(WalletPeriod state,Wallet local,CancellationToken cancel)
    {
        if(!state.Remote)return state.Data.Frozen??Combined(state.Provider,local);
        if((SharedRemote(state,cancel)?.Total??Stopped(state)) is {} shared)return SharedWallet(shared,shared.Balance??state.Data.Last!.Balance);
        var t=ReadTotals(state,cancel);
        return new(0,t.PastCredit,t.PastSpent,t.TotalCredit-t.PastCredit,t.Gift,t.TotalSpent-t.PastSpent,
            Missing:t.Missing,ObservedBalance:state.Data.Last!.Balance);
    }

    public WalletSnapshot Snapshot(string provider,CancellationToken cancel=default)
    {
        lock(gate)
        {
            var p=Period(provider);
            var binding=Remote(provider);
            var wallet=DisplayWallet(p,WalletOf(provider),cancel);
            var last=p.Data.Last;
            var link=ActiveLink(p);
            var peer=SharedRemote(p,cancel)?.Total??Stopped(p);
            var copy=link is {Mode:"local"}?Imported(provider):null;
            var baseline=p.Remote?Unpack<Baseline>(One("SELECT data FROM wallet_baseline WHERE period=$0",p.Id)):null;
            var periods=OptionsFor(provider,cancel);
            var t=p.Remote && peer==null?ReadTotals(p,cancel):null;
            var estimate=p.Remote?peer?.Estimate??t?.Estimate:wallet.Spent;
            var localPaid=new Dictionary<string,decimal>();
            if(!p.Remote && Imported(provider)!=null)
            {
                foreach(var row in StreamRows("SELECT data FROM wallet_day WHERE period=$0",cancel,p.Id))
                    foreach(var (unit,value) in Unpack<WalletDay>(row[0]).Paid??[])localPaid[unit]=localPaid.GetValueOrDefault(unit)+value;
                foreach(var (_,money) in ImportedDays(p.Id,"","9999-12-31",cancel))
                    foreach(var (unit,value) in money.Paid)localPaid[unit]=localPaid.GetValueOrDefault(unit)+value;
            }
            var basis=last==null?"本地消费":p.Data.CounterInterrupted?"计量口径已变化":last.Used!=null?"累计扣费":"仅余额";
            if(peer!=null)basis=p.Data.CounterInterrupted?"计量口径已变化":peer.EstimatedCharge?"含余额推算":"站点消费";
            decimal? actual=peer?.SpendConflict==true?null:peer?.Actual;
            if(peer==null && baseline?.First.Used is decimal initial && last?.Used>=initial && last.Scale==baseline.First.Scale &&
                !p.Data.CounterInterrupted)
                actual=last.Used-initial;
            var comparable=peer==null && !p.Replica && actual!=null && wallet.Missing==0 &&
                One("SELECT 1 FROM facts WHERE provider=$0 AND branch IS NOT NULL AND at>$1 LIMIT 1",provider,last?.At)==null;
            return new(provider,p.Id,p.Kind,p.Replica?"replica":binding?.Stale==true?"stale":p.Status,p.Revision,BalanceValue(provider).Amount,peer?.ObservedAt??last?.At,link?.Cutoff??p.Start,
                peer?.CreditPending??(baseline?.Credit.Choice=="skip" && !p.Data.CreditChecked),
                peer?.SpendPending??(baseline?.Spend.Choice=="skip" && !p.Data.SpendChecked),
                p.PaidUnit,wallet,periods,p.Remote?0:PendingSpend(provider,cancel),estimate,actual,comparable?actual-estimate:peer?.Difference,basis,
                peer?.Paid??t?.Paid??localPaid,p.Remote && !p.Replica?RecentStatus(provider):null,
                link!=null,copy?.Through,copy?.Recalculated??0,peer?.Conflicts??copy?.Conflicts??0,
                peer?.PartialDays??0,peer?.CreditConflict??false,peer?.SpendConflict??false,link is {Modern:true}?PendingBook(link):link!=null && HasSyncPending,
                p.Data.PaymentRate,p.Data.PaymentCurrency??p.Unit,link?.Modern==true);
        }
    }
}
