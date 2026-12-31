using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    // Wallet cards need charges and paid totals. An opened wallet needs pending entries instead.
    public object WalletPage(string? selected,CancellationToken cancel)
    {
        if(selected!=null)
        {
            lock(gate)
            {
                cancel.ThrowIfCancellationRequested();
                var provider=Find<Provider>("providers",selected);
                var snapshot=Snapshot(selected,cancel);
                var wallet=snapshot.Wallet;
                var available=Balance(selected,wallet);
                var (pendingSpend,pendingReceipt,pendingRemote)=PendingAmounts(selected,available,cancel);
                var period=Period(selected);
                var review=CheckRows(period);
                var checks=review.Where(x=>x.Entry.Kind is "pending" or "conflict").ToArray();
                var local=LocalDisplay(period,review);
                var history=HistoryOf(period);
                var account=new {provider,wallet,available,snapshot,local,history,checks,split=ActiveLink(period)?.Split==true,
                    localTotals=new BookAmounts(history.Credit+local.Credit,history.Spend+local.Spend),pendingSpend,pendingReceipt,pendingRemote,wallet.Credit,wallet.TotalCredit,
                    postedSpend=wallet.NetSpent-pendingSpend,postedTotal=wallet.TotalSpent-pendingSpend};
                return new {accounts=new[]{account},overview=Array.Empty<Summary>()};
            }
        }
        var page=ReadWallets(cancel,null,true);
        return new {accounts=page.Accounts.Select(a=>new {a.Provider,a.Today,a.ThisMonth,wallet=new {a.Wallet.Missing},
            available=new {a.Available.Amount,a.Available.Source,a.Available.Pending}}).ToArray(),page.Overview};
    }
    (decimal Spend,decimal Receipt,decimal? Remote) PendingAmounts(string id,BalanceInfo available,CancellationToken cancel)
    {
        // SQLite SUM would round decimal amounts to doubles.
        var pending=Period(id).Remote?0:PendingSpend(id,cancel);
        var receipts=StreamRows("""
            SELECT r.data FROM config c JOIN remote_reports r ON r.id=substr(c.k,9)
            JOIN wallet_entry e ON e.kind='report' AND e.id=r.id JOIN wallet_state s ON s.activePeriod=e.period
            WHERE c.k LIKE 'pending:%' AND c.v=$0 AND r.provider=$1
            """,cancel,Pack(id),id).Sum(x=>Unpack<Evidence>(x[0]).Net??0);
        decimal? remote=available.Remote is {Period:{} period,Last:{} last}
            ?period.Debit??Math.Max(0,period.Opening+period.Receipts-last.Balance):null;
        return (pending,receipts,remote);
    }
    decimal PendingSpend(string id,CancellationToken cancel)=>(Imported(id)?.Pending??0)+StreamRows("""
            SELECT amount FROM facts INDEXED BY pending WHERE provider=$0 AND settled=0
            AND branch IS NOT NULL AND amount IS NOT NULL
            """,cancel,id).Sum(x=>decimal.Parse((string)x[0]!,System.Globalization.CultureInfo.InvariantCulture));

    public WalletReport Wallets(CancellationToken cancel=default,string? selected=null)=>ReadWallets(cancel,selected,false);
    WalletReport ReadWallets(CancellationToken cancel,string? selected,bool cards)
    {
        lock (gate)
        {
            var today = DayAgo(0); var first = today[..8] + "01";
            var accounts = StreamRows("SELECT providers.data,wallets.data FROM providers JOIN wallets USING(id) WHERE $0 IS NULL OR id=$0",cancel,selected).Select(r =>
            {
                var provider = Unpack<Provider>(r[0]);
                var period=Period(provider.Id);
                var wallet=DisplayWallet(period,Unpack<Wallet>(r[1]),cancel);
                var day = new Totals(); var month = new Totals(); var paid = new Dictionary<string, decimal>();
                var shared=SharedRemote(period,cancel);
                decimal dayCorrection=0,monthCorrection=0;
                if(shared==null || !cards)
                    foreach (var x in StreamRows("SELECT data,day FROM buckets WHERE provider=$0 AND day BETWEEN $1 AND $2 AND history=0", cancel,provider.Id, first, today))
                    {
                        var t = cards?ReportRow(x[0]):Unpack<Totals>(x[0]); month.Merge(t); if ((string)x[1]! == today) day.Merge(t);
                    }
                if(shared==null)
                    foreach (var x in StreamRows("SELECT data FROM movements WHERE provider=$0 AND day BETWEEN $1 AND $2",cancel,provider.Id,first,today))
                    {
                        var m = Unpack<Movement>(x[0]);
                        if(!LegacyJournal(period) && m.Period!=period.Id)continue;
                        if(m.Kind=="本地消费校准")
                        {
                            monthCorrection+=m.Amount;
                            if(m.Day==today)dayCorrection+=m.Amount;
                        }
                        if (m.Unit != null) paid[m.Unit] = paid.GetValueOrDefault(m.Unit) + (m.Paid ?? m.Credit);
                    }
                decimal? peerToday=null,peerMonth=null;
                if(shared!=null)
                {
                    var conflict=false;
                    foreach(var (date,summary) in shared.Summaries)
                    {
                        if(string.CompareOrdinal(date,first)<0 || string.CompareOrdinal(date,today)>0)continue;
                        if(date==today)peerToday=summary.Actual;
                        conflict|=summary.SpendConflict;
                        if(summary.Actual is decimal cost)peerMonth=(peerMonth??0)+cost;
                        foreach(var (unit,value) in summary.Paid)paid[unit]=paid.GetValueOrDefault(unit)+value;
                    }
                    if(conflict)peerMonth=null;
                }
                if(!period.Remote)
                    foreach(var (date,m) in ImportedDays(period.Id,first,today,cancel))
                    {
                        foreach(var (unit,value) in m.Paid)paid[unit]=paid.GetValueOrDefault(unit)+value;
                        if(m.Spent==0 && m.Correction==0)continue;
                        peerMonth=(peerMonth??0)+m.Spent+m.Correction;
                        if(date==today)peerToday=(peerToday??0)+m.Spent+m.Correction;
                    }
                Charge For(Totals t,string start,decimal? extra)
                {
                    if(shared!=null || period.Replica)return new(extra,extra==null?"暂无结算":"云端已知消费");
                    var charge=LocalCharge(t,start);
                    return extra==null || charge.Source=="实扣"?charge:new((charge.Amount??0)+extra,"跨设备消费");
                }
                Charge LocalCharge(Totals t,string start)
                {
                    if(!LegacyJournal(period))return WalletCharge(period,start,today,cancel);
                    var correction=start==today?dayCorrection:monthCorrection;
                    var result=Expense(provider.Id,start,today,t.Cost.TryGetValue(provider.Currency,out var amount)?amount-correction:null,t.Unknown,cancel);
                    return correction!=0 && result.Source=="本地估算"?result with {Source="本地校准"}:result;
                }
                var available=Balance(provider.Id,wallet,includeSmall:!cards);
                var (pending,receipts,remotePending)=cards?default:PendingAmounts(provider.Id,available,cancel);
                return new Account(provider,wallet,day,month,paid,available,wallet.Credit,wallet.TotalCredit,
                    For(day,today,peerToday),For(month,first,peerMonth),pending,receipts,remotePending);
            }).ToArray();
            if(selected!=null)return new(accounts,[]);
            var units = accounts.SelectMany(a => a.Paid.Keys.Append(a.Provider.Currency)).Distinct();
            // Archived wallets retain transactions, but their balances are no longer available.
            var overview = units.Select(unit =>
            {
                var group = accounts.Where(a => a.Provider.Currency == unit).ToArray();
                var paid = accounts.Where(a=>a.Paid.ContainsKey(unit)).ToArray();
                var active=group.Where(a=>a.Provider.State=="active").ToArray();
                static decimal? Total(Charge[] values)=>values.Any(v=>v.Amount!=null)?values.Sum(v=>v.Amount):null;
                static string Basis(Charge[] values)
                {
                    var distinct=values.Where(x=>x.Amount!=null).Select(x=>x.Source).Distinct().ToArray();
                    if(distinct.Length==1)return distinct[0];
                    if(distinct.Length==0 && values.Any(x=>x.Source=="暂无结算"))return "暂无结算";
                    var actual=values.Count(x=>x.Source=="实扣");
                    return actual==0?"多种口径":actual==values.Count(x=>x.Amount!=null)?"实扣":"部分实扣";
                }
                var days=group.Select(a=>a.Today).ToArray();var months=group.Select(a=>a.ThisMonth).ToArray();
                return new Summary(unit,active.Length==0?null:active.Sum(a=>a.Available.Amount),Total(days),Total(months),
                    paid.Length==0?null:paid.Sum(a=>a.Paid[unit]),group.Sum(a=>a.Today.Source=="实扣"?0:a.Day.Unknown),
                    group.Sum(a=>a.ThisMonth.Source=="实扣"?0:a.Month.Unknown),Basis(days),Basis(months));
            }).ToArray();
            return new(accounts,overview);
        }
    }
    public Movement[] Receipts(string provider,int page,CancellationToken cancel=default)
    {
        lock(gate)return StreamRows("""
            SELECT m.data FROM movements m JOIN wallet_entry e ON e.id=m.id AND e.kind='movement'
            JOIN wallet_state s ON s.provider=m.provider AND s.activePeriod=e.period
            WHERE m.provider=$0 AND (m.id GLOB 'remote:*' OR json_extract(m.data,'$.kind')='入账')
            ORDER BY m.rowid DESC LIMIT 25 OFFSET $1
            """,cancel,provider,Math.Max(page,0)*25L).Select(r=>Unpack<Movement>(r[0])).ToArray();
    }
    public Movement[] Movements(string id, int page = 0,CancellationToken cancel=default)
    {
        lock(gate)
        {
            if(One("SELECT 1 FROM wallet_peer p JOIN wallet_period w ON p.period=w.id WHERE w.provider=$0 LIMIT 1",id)!=null)
                return CombinedMovements(id,null,null,null,Math.Max(page,0),cancel).Take(100).ToArray();
            return StreamRows("SELECT data FROM movements WHERE provider=$0 ORDER BY rowid DESC LIMIT 100 OFFSET $1",
                cancel,id,Math.Max(page,0)*100L).Select(x=>BranchLabel(Unpack<Movement>(x[0]))).ToArray();
        }
    }
}
