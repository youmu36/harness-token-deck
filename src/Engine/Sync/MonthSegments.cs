using static Deck.SyncFormat;
using static Deck.SyncValidation;

namespace Deck;

public sealed partial class Ledger
{
    static IEnumerable<(PartRef File,byte[] Data)> SplitMonth(MonthPart month,long revision,string commit)
    {
        if(month.Days.Length==0)yield break;
        // A permission change can replace a projection even if its source publication did not change.
        var days=month.Days.Select(d=>d with {Revision=revision}).ToArray();
        (PartRef,byte[]) Build(CloudDay[] entries,string? segment)
        {
            var part=month with {Days=entries};
            var data=ReportCompression.EncodePart(part);
            var slot=segment==null?month.Month:month.Month+"-"+segment;
            var path=PartPath(month.Device,month.Lineage,month.WalletId,slot,commit);
            return (new(path,data.Length,revision,month.WalletId,month.Month,segment),data);
        }
        if(days.Sum(d=>d.Rows.Length)<3200)
        {
            (PartRef,byte[]) result=default;
            try{result=Build(days,null);}
            catch(InvalidDataException){ /* Retry the bounded per-day form below. */ }
            if(result.Item1!=null){yield return result;yield break;}
        }
        foreach(var group in days.GroupBy(d=>d.Day))yield return Build(group.ToArray(),group.Key[8..]);
    }
}
