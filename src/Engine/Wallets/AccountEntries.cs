using static Deck.Rules;
namespace Deck;

public sealed record LocalHistory(decimal Credit,decimal Spend);
public sealed record WalletCheck(string Axis,BookRow Entry);
public sealed record CheckChoice(string Provider,string Period,string Axis,string Id,long Revision,string Kind,
    decimal Amount,string? Owner=null,decimal? Expected=null);

public sealed partial class Ledger
{
    const string Upgrade115="""
        CREATE TABLE book_credit(seq INTEGER PRIMARY KEY AUTOINCREMENT,period TEXT NOT NULL,id TEXT NOT NULL,
            at INTEGER NOT NULL,data TEXT NOT NULL,UNIQUE(period,id));
        CREATE INDEX credit_range ON book_credit(period,at);
        CREATE INDEX credit_cursor ON book_credit(period,seq);
        CREATE INDEX credit_check ON book_credit(period,json_extract(data,'$.from'));
        CREATE TABLE book_spend(seq INTEGER PRIMARY KEY AUTOINCREMENT,period TEXT NOT NULL,id TEXT NOT NULL,
            at INTEGER NOT NULL,data TEXT NOT NULL,UNIQUE(period,id));
        CREATE INDEX spend_range ON book_spend(period,at);
        CREATE INDEX spend_cursor ON book_spend(period,seq);
        CREATE INDEX spend_check ON book_spend(period,json_extract(data,'$.from'));
        PRAGMA user_version=115;
        """;

    static string EntryTable(string axis)=>axis switch {
        "credit"=>"book_credit","spend"=>"book_spend",_=>throw new InvalidDataException("未知收支类型")};
    BookRow? LocalRow(string period,string axis,string id)=>
        One($"SELECT data FROM {EntryTable(axis)} WHERE period=$0 AND id=$1",period,id) is string json?
            Unpack<BookRow>(json):null;
    void StoreRow(string period,string axis,BookRow row)
    {
        Run($"INSERT OR REPLACE INTO {EntryTable(axis)}(period,id,at,data) VALUES($0,$1,$2,$3)",
            period,row.Id,row.At,Pack(row));
    }
    void TrackCharge(Fact fact,int sign)
    {
        if(!booksReady || fact.Period==null || fact.Amount==null)return;
        var u=fact.U;
        var key=SplitRows.Key(fact.Source,u.Response??u.Key);
        var before=LocalRow(fact.Period,"spend",key);
        if(before==null && sign<0)return;
        StoreRow(fact.Period,"spend",new(key,u.At,sign>0?fact.Amount.Value:0,
            (before?.Revision??-1)+1,"usage"));
    }
    void TrackFunding(string period,string id,long at,decimal principal,Deposit? order=null,decimal? extra=null)
    {
        if(!booksReady)return;
        var sourceKey="order-key:"+period+":"+id;
        var reference=order?.OrderNumber??order?.Reference;
        if(order is {Proof:"网页核对",OrderNumber:null} && reference!=null && !reference.Contains(':'))
            reference="new:"+reference;
        var key=reference!=null?SplitRows.Key("order",reference):
            One("SELECT v FROM config WHERE k=$0",sourceKey) is string json?Unpack<string>(json):SplitRows.Key("fund",id);
        if(order!=null)Put(sourceKey,key);
        var before=LocalRow(period,"credit",key);
        if(order==null && before?.Amount==principal && (extra==null || before.Bonus==extra))return;
        StoreRow(period,"credit",new(key,at,principal,(before?.Revision??-1)+1,reference!=null || before?.Reference!=null?"order":"fund",
            reference??before?.Reference,Paid:order?.Paid??before?.Paid,Unit:order?.Unit??before?.Unit,
            Bonus:extra??order?.Bonus??before?.Bonus??0));
    }

    LocalHistory HistoryOf(WalletPeriod p)
    {
        if(One("SELECT v FROM config WHERE k=$0","local-history:"+p.Id) is string raw)return Unpack<LocalHistory>(raw);
        if(p.Remote)return new(PastAmount(p,"credit"),PastAmount(p,"spend"));
        var w=WalletOf(p.Provider);
        return new(w.PastCredit,w.PastSpent);
    }
    public void SetLocalHistory(string provider,string period,long revision,LocalHistory values)=>Write(()=>
    {
        ActiveProvider(provider);
        var p=Period(provider);
        Require(p.Id==period && !p.Replica && p.Revision==revision && values.Credit>=0 && values.Spend>=0,StaleWallet);
        var old=HistoryOf(p);
        if(old==values)return;
        Put("local-history:"+period,values);
        Put("history-edit:"+period+":"+Id(),new{Before=old,After=values,At=Now});
        Run("UPDATE wallet_state SET revision=revision+1 WHERE provider=$0",provider);
    });

    // Observations are evidence, never a payment or a debit. Only the remaining
    // unexplained amount is offered after delayed usage and cloud receipts arrive.
    void RememberCheck(WalletPeriod p,string axis,long from,long at,decimal gross,decimal? balance)
    {
        if(gross<=0 || at<=from)return;
        var id=SplitRows.Key("check",axis,from,at,gross,balance);
        StoreRow(p.Id,axis,new(id,at,0,0,"pending",From:from,Gross:gross,Balance:balance));
    }
    BookRow[] ChecksFor(WalletPeriod p,string axis,BookPacket[] history)
    {
        var shared=history.Where(x=>x.Stream==axis).SelectMany(x=>x.Rows!).ToArray();
        var table=EntryTable(axis);
        var first=(long?)One($"SELECT min(json_extract(data,'$.from')) FROM {table} WHERE period=$0",p.Id);
        var cloudFirst=shared.Min(x=>x.From);
        if(first==null && cloudFirst==null && shared.Length==0)return [];
        var from=Math.Min(first??long.MaxValue,cloudFirst??long.MaxValue);
        var local=Rows($"SELECT data FROM {table} WHERE period=$0 AND at>$1",p.Id,from).Select(x=>Unpack<BookRow>(x[0]));
        return SplitRows.Resolve(local.Concat(shared)).Where(r=>r.From!=null || r.Kind=="conflict").ToArray();
    }
    WalletCheck[] CheckRows(WalletPeriod p)
    {
        var history=ActiveLink(p) is {Split:true} link?Packets(link.WalletId):[];
        return new[]{"credit","spend"}.SelectMany(axis=>ChecksFor(p,axis,history)
            .Select(r=>new WalletCheck(axis,r))).OrderByDescending(c=>c.Entry.At).ToArray();
    }
    internal WalletCheck[] Outstanding(WalletPeriod p)=>CheckRows(p)
        .Where(r=>r.Entry.Kind is "pending" or "conflict").ToArray();

    BookAmounts LocalDisplay(WalletPeriod p,WalletCheck[] all)
    {
        var amounts=DeviceAmounts(p.Id);
        decimal Added(string axis)=>all.Where(x=>x.Axis==axis && x.Entry.Kind=="local" &&
            LocalRow(p.Id,axis,x.Entry.Id)?.Kind=="local").Sum(x=>x.Entry.Amount);
        return amounts with {Credit=amounts.Credit+Added("credit"),Spend=amounts.Spend+Added("spend")};
    }
    public void DecideCheck(CheckChoice c)=>Write(()=>
    {
        ActiveProvider(c.Provider);
        var p=Period(c.Provider);
        Require(p.Id==c.Period && !p.Replica && c.Kind is "local" or "other" or "known" or "gift" or "refund" or "adjust",StaleWallet);
        Require(c.Owner==null || SyncFormat.ValidAlias(c.Owner),"请核对归属设备");
        Require(c.Kind!="other" || ActiveLink(p) is {Split:true},"未关联共享钱包，请选本机补记或已统计");
        var row=Outstanding(p).SingleOrDefault(x=>x.Axis==c.Axis && x.Entry.Id==c.Id)?.Entry
            ??throw new InvalidDataException("该事项已处理或被新记录覆盖");
        Require(row.Revision==c.Revision && (c.Expected==null || c.Expected==row.Gross) &&
            c.Amount>=0 && c.Amount<=row.Gross && (c.Kind is "local" or "other"?c.Amount>0:c.Amount==0),StaleWallet);
        var published=ActiveLink(p) is {Split:true} link?Packets(link.WalletId)
            .Where(x=>x.Stream==c.Axis).SelectMany(x=>x.Rows!).FirstOrDefault(x=>x.Id==c.Id):null;
        var original=LocalRow(p.Id,c.Axis,row.Id)??published;
        Require(original!=null,StaleWallet);
        var owner=c.Kind=="local"?Identity?.Settings.Alias:c.Owner;
        StoreRow(p.Id,c.Axis,original! with {Amount=c.Amount,Revision=c.Revision+1,Owner=owner,Shared=published!=null,
            Kind=row.From==null?original.Kind:c.Kind});
        Revise(p.Provider);
    });

    public void AddLocalEntry(string provider,string period,string axis,decimal amount,string? orderNumber)=>Write(()=>
    {
        ActiveProvider(provider);
        var p=Period(provider);
        Require(p.Id==period && !p.Replica && amount>0 && axis is "credit" or "spend",StaleWallet);
        if(axis=="credit")
        {
            Require(p.Remote && orderNumber is {Length:>0 and <=128} && !orderNumber.Any(char.IsControl),"请提供可核对的充值编号");
            var reference=Remote(provider)?.Kind=="New API"?"new:"+orderNumber:"order-no:"+orderNumber;
            var deposit=new Deposit(reference,Now,amount,"手动核实");
            Require(!ReceiptSeen(p,deposit),"该订单已经登记");
            var ev=new Evidence(Id(),provider,Remote(provider)?.Id??"",Now-1,Now,Day(Now,p.Offset),p.Data.Last!.Balance,null,amount);
            PostVerified(p,ev,deposit);
        }
        else
        {
            var at=Now;
            var id=Id();
            StoreRow(period,axis,new(id,at,amount,1,"usage",Owner:Identity?.Settings.Alias));
            RecordDevice(period,"spend",amount,at,"adjust");
            if(!p.Remote)
            {
                var wallet=WalletOf(provider);
                SaveWallet(provider,wallet with {Spent=wallet.Spent+amount});
                var day=Day(at,p.Offset);
                var d=DayOf(period,day);
                SaveDay(period,day,d with {Spent=d.Spent+amount});
                Move(new(id,provider,day,"补记消费",-amount,At:at));
            }
            else Revise(provider);
        }
    });
}
