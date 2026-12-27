using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    string DayAgo(int days) => Day(Now - days * 86400000L, Settings.Offset);

    long Midnight(string day) => Midnight(day,Settings.Offset);

    static long Midnight(string day,int offset) => new DateTimeOffset(DateTime.ParseExact(day,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),
        TimeSpan.FromMinutes(offset)).ToUnixTimeMilliseconds();

    int OffsetAt(long at,int fallback)=>One("SELECT v FROM config WHERE k LIKE 'zone:%' AND cast(substr(k,6) AS INTEGER)<=$0 ORDER BY k DESC LIMIT 1",at) is string v?int.Parse(v):fallback;
}
