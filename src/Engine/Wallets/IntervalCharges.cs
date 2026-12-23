using System.Globalization;
namespace Deck;

public sealed partial class Ledger
{
    // Observed balance and calibration share (from, until]. Journal imports use [from, until).
    IEnumerable<(string Day,decimal? Amount,bool Settled)> IntervalCharges(
        string provider,long from,long until,CancellationToken cancel)
    {
        foreach(var row in StreamRows("""
            SELECT day,amount,settled FROM facts WHERE provider=$0 AND branch IS NOT NULL AND at>$1 AND at<=$2
            ORDER BY at,id
            """,cancel,provider,from,until))
            yield return ((string)row[0]!,row[1] is string price?decimal.Parse(price,CultureInfo.InvariantCulture):null,
                (long)row[2]! != 0);
    }
}
