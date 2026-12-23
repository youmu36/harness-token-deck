namespace Deck;

public sealed partial class Ledger
{
    // A hint belongs to the closed remote interval, never to a usage fact or a local debit.
    // Recheck recent intervals on read: delayed local events can arrive after a quiet poll.
    Evidence WithDeviceHint(Evidence entry,CancellationToken cancel=default)
    {
        if(entry.Kind!="静默汇总" || entry.From>=entry.At ||
            !(entry.Debit>0 || entry.Debit==null && entry.Net<0))return entry;
        if(entry.SuspectedOtherDevice==false)return entry;
        var retained=entry.From>=Midnight(DayAgo(7));
        // Older releases did not store a verdict. Missing pruned facts are not evidence.
        if(!retained && entry.SuspectedOtherDevice!=true)return entry;
        bool Matches(string? provider)=>One("""
            SELECT 1 FROM facts WHERE provider IS $0 AND branch IS NOT NULL
                AND at>$1 AND at<=$2 LIMIT 1
            """,provider,entry.From,entry.At)!=null;
        // Unknown routing cannot rule out this account. Free and unpriced requests count.
        bool local=Matches(entry.Provider) || Matches(null);
        if(!local && !retained)
        {
            // A compressed slice only retains its first and last timestamps. If it
            // overlaps the interval, conservatively suppress the hint.
            var first=Rules.Day(entry.From,-720);
            var last=Rules.Day(entry.At,840);
            local=StreamRows("""
                SELECT data FROM branch_archive WHERE day BETWEEN $0 AND $1 AND provider IN ($2,'')
                """,cancel,first,last,entry.Provider).Select(x=>Unpack<BranchSlice>(x[0]))
                .Any(slice=>slice.Last>entry.From && slice.First<=entry.At);
        }
        return entry with {SuspectedOtherDevice=!local};
    }

    Funds RemoteRow(Evidence entry,Marker? mark,CancellationToken cancel)=>new(WithDeviceHint(entry,cancel),mark);
}
