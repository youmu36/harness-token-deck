using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    IEnumerable<BookDay> OpeningDays(WalletPeriod period,bool migration)
    {
        if(migration && SharedRemote(period) is {} shared)
        {
            foreach(var (date,day) in shared.Summaries)
                yield return new(date,day.Actual??day.Estimate??0,day.Credit);
            yield break;
        }
        foreach(var row in StreamRows("SELECT day,data FROM wallet_day WHERE period=$0",default,period.Id))
        {
            var day=Unpack<WalletDay>(row[1]);
            yield return new((string)row[0]!,period.Remote?day.Estimate:day.Spent,day.Credit);
        }
        if(migration && !period.Remote)
            foreach(var (day,money) in ImportedDays(period.Id,"","9999-12-31",default))
                yield return new(day,money.Spent,money.Credit);
    }

    IEnumerable<(string Axis,decimal Amount,long? At)> BookEntriesSince(string period,long seq)
    {
        foreach(var row in StreamRows("""
            SELECT axis,amount,occurred FROM book_entry WHERE period=$0 AND seq>$1 ORDER BY seq
            """,default,period,seq))
            yield return ((string)row[0]!,AmountValue(row[1]),(long?)row[2]);
    }

    // Keep the V5 wire format. Each change represents one axis of a day's net change, with
    // a fresh aggregate ID, accounting midnight and publication time, never a source row.
    BookChange[] DailyChanges(SyncLink link,long seq,long stamp,BookTotals? totals,IEnumerable<BookDay> opening)
    {
        var sums=new Dictionary<(string Axis,long? At),decimal>();
        void Add(string axis,long? at,decimal amount)
        {
            if(amount!=0)sums[(axis,at)]=sums.GetValueOrDefault((axis,at))+amount;
        }
        foreach(var day in opening)
        {
            var midnight=Midnight(day.Day,link.Offset);
            Add("spend",midnight,day.Spend);
            Add("credit",midnight,day.Credit);
        }
        foreach(var (axis,amount,at) in BookEntriesSince(link.LocalPeriod,seq))
        {
            long? bucket=null;
            if(at is {} time)
            {
                bucket=Midnight(Day(time,link.Offset),link.Offset);
                // Older site cutoffs can bisect a day. Keep the two sides distinguishable
                // without exporting the transaction time.
                var through=axis=="credit"?totals?.Credit.Through:totals?.Spend.Through;
                if(bucket<=through && time>through)bucket=through+1;
            }
            Add(axis,bucket,amount);
        }
        return sums.Where(x=>x.Value!=0).Select(x=>new BookChange(Id(),x.Key.Axis,x.Value,x.Key.At,stamp,
            x.Key.At==null?"adjust":x.Key.Axis=="credit"?"fund":"usage")).ToArray();
    }
}
