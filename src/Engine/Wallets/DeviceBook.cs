namespace Deck;

public sealed partial class Ledger
{
    BookAmounts DeviceAmounts(string period)=>One("SELECT v FROM config WHERE k=$0","book:"+period)
        is string value?Unpack<BookAmounts>(value):new(0,0);

    public BookAmounts LocalAmounts(string provider)
    {
        lock(gate)return DeviceAmounts(Period(provider).Id);
    }

    // Called within the same transaction as the fact or funding correction. A later settlement is not a new debit.
    void RecordDevice(string period,string axis,decimal delta,long occurred,string kind)
    {
        if(!booksReady || delta==0)return;
        var before=DeviceAmounts(period);
        Run("INSERT INTO book_entry(period,id,axis,amount,occurred,stamp,kind) VALUES($0,$1,$2,$3,$4,$5,$6)",
            period,Id(),axis,AmountText(delta),occurred,Now,kind);
        var seq=(long)One("SELECT last_insert_rowid()")!;
        Put("book:"+period,new BookAmounts(before.Credit+(axis=="credit"?delta:0),before.Spend+(axis=="spend"?delta:0),seq));
    }
}
