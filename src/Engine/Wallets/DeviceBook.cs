using static Deck.Rules;

namespace Deck;

public sealed record BookEdit(string Provider,string Period,long Revision,decimal? Credit,decimal? Spend,
    string Command,string? Original=null,bool Fund=false);

public sealed partial class Ledger
{
    BookAmounts DeviceAmounts(string period)=>One("SELECT v FROM config WHERE k=$0","book:"+period)
        is string value?Unpack<BookAmounts>(value):new(0,0);

    public BookAmounts LocalAmounts(string provider)
    {
        lock(gate)return DeviceAmounts(Period(provider).Id);
    }

    BookChange Change(object?[] r)=>new((string)r[0]!, (string)r[1]!,AmountValue(r[2]),(long?)r[3],(long)r[4]!, (string)r[5]!, (string?)r[6]);
    const string Entries="SELECT id,axis,amount,occurred,stamp,kind,original FROM book_entry WHERE period=$0 ";
    public BookChange[] BookHistory(string provider)
    {
        lock(gate)return Rows(Entries+"ORDER BY seq DESC LIMIT 200",Period(provider).Id).Select(Change).ToArray();
    }

    // Called within the same transaction as the fact or funding correction. A later settlement is not a new debit.
    void RecordDevice(string period,string axis,decimal delta,long? occurred,string kind,string? original=null)
    {
        if(!booksReady || delta==0)return;
        var before=DeviceAmounts(period);
        Run("INSERT INTO book_entry(period,id,axis,amount,occurred,stamp,kind,original) VALUES($0,$1,$2,$3,$4,$5,$6,$7)",
            period,Id(),axis,AmountText(delta),occurred,Now,kind,original);
        var seq=(long)One("SELECT last_insert_rowid()")!;
        Put("book:"+period,new BookAmounts(before.Credit+(axis=="credit"?delta:0),before.Spend+(axis=="spend"?delta:0),seq));
    }

    public object PreviewDevice(BookEdit edit)
    {
        lock(gate)
        {
            var period=Period(edit.Provider);
            var current=DeviceAmounts(period.Id);
            Require(period.Id==edit.Period && current.Revision==edit.Revision,StaleWallet);
            Require(edit.Credit is not <0 && edit.Spend is not <0 && (edit.Credit!=null || edit.Spend!=null),"请填写非负金额");
            var credit=edit.Fund?current.Credit+edit.Credit??current.Credit:edit.Credit??current.Credit;
            var spend=edit.Spend??current.Spend;
            var link=ActiveLink(period);
            var cloud=link is {Modern:true}?SupplierBook(link.WalletId):null;
            var at=edit.Fund?Now:edit.Original==null?(long?)null:
                (long?)One("SELECT occurred FROM book_entry WHERE id=$0 AND period=$1",edit.Original,period.Id);
            decimal? Effect(BookField? field,decimal delta)=>field?.Value==null?null:
                field.Through!=null && (at==null || at<=field.Through)?0:delta;
            return new {credit,spend,creditEffect=Effect(cloud?.Totals.Credit,credit-current.Credit),
                spendEffect=Effect(cloud?.Totals.Spend,spend-current.Spend)};
        }
    }

    public void EditDevice(BookEdit edit)=>Write(()=>
    {
        ActiveProvider(edit.Provider);
        var period=Period(edit.Provider);
        var key="book-receipt:"+Name(edit.Command);
        if(One("SELECT v FROM config WHERE k=$0",key) is string receipt)
        {
            Require(Unpack<BookEdit>(receipt)==edit,StaleWallet);
            return;
        }
        var current=DeviceAmounts(period.Id);
        Require(period.Id==edit.Period && current.Revision==edit.Revision,StaleWallet);
        Require(edit.Credit is not <0 && edit.Spend is not <0 && (edit.Credit!=null || edit.Spend!=null),"请填写非负目标金额");
        Require(!edit.Fund || period.Remote && edit.Credit>0 && edit.Spend==null && edit.Original==null,"请核对充值金额");
        void Edit(string axis,decimal? target,decimal old)
        {
            if(target==null)return;
            long? occurred=null;
            if(edit.Original is {} id)
            {
                var row=Rows(Entries+"AND id=$1 AND axis=$2",period.Id,id,axis).SingleOrDefault();
                Require(row!=null,"请选择同一期间的原始账目");
                occurred=Change(row!).Occurred;
            }
            else if(edit.Fund)occurred=Now;
            RecordDevice(period.Id,axis,edit.Fund?target.Value:target.Value-old,occurred,
                edit.Fund?"fund":edit.Original==null?"adjust":"correct",edit.Original);
        }
        Edit("credit",edit.Credit,current.Credit);
        Edit("spend",edit.Spend,current.Spend);
        Put(key,edit);
    });

    // Keep the legacy ledger available for reconciliation. Neither a receipt nor a balance observation calls RecordDevice.
    public object DeviceBookView(string provider)
    {
        lock(gate)
        {
            var period=Period(provider);
            var link=ActiveLink(period);
            var local=DeviceAmounts(period.Id);
            var cloud=link is {Modern:true}?SupplierBook(link.WalletId):null;
            var stopped=link==null && One("SELECT v FROM config WHERE k=$0","stopped-book:"+period.Id) is string json?
                Unpack<BookTotals>(json):null;
            return new {local,history=BookHistory(provider),cloud=cloud?.Totals??stopped,stopped=stopped!=null,
                modern=link?.Modern==true,pending=cloud?.Pending??0,period=period.Id};
        }
    }
}
