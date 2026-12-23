using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    public BranchInfo[] Branches(string source)
    {
        lock (gate)
        {
            var from = DayAgo(6); var today = DayAgo(0);
            return Rows("""
                SELECT b.id,b.session,b.number,b.first,b.last,b.day,b.model,
                       s.serial,s.started
                FROM branches b JOIN session_numbers s USING(session) WHERE b.source=$0 ORDER BY b.last DESC,b.id DESC LIMIT 500
                """, source)
                .Select(r => new BranchInfo((long)r[0]!, (string)r[1]!, (long)r[2]!, (long)r[3]!, (long)r[4]!, (string)r[5]!, (string)r[6]!, Activity(Now - (long)r[4]!),
                    string.CompareOrdinal((string)r[5]!, from) >= 0 && string.CompareOrdinal((string)r[5]!, today) <= 0, (long)r[7]!, (long)r[8]!)).ToArray();
        }
    }
}
