using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    void RemoveNumber(string session,object?[] old)
    {
        Run("DELETE FROM session_numbers WHERE session=$0",session);
        Run("UPDATE session_numbers SET serial=serial-1 WHERE source=$0 AND day=$1 AND started>=$2 AND serial>$3",old);
    }

    void RetireNumber(string retired,string session)
    {
        var old=Rows("SELECT source,day,started,serial FROM session_numbers WHERE session=$0",retired).Single();
        RemoveNumber(retired,old);
        Run("UPDATE manual_routes SET session=$0 WHERE session=$1",session,retired);
    }

    // Allocate once, in the fact transaction. A continuation never consults today's counter.
    void NumberSession(string source,string session,Usage u,int offset)
    {
        var start=u.Started is long first && first>=0 && first<u.At?first:u.At;
        var old=Rows("SELECT source,day,started,serial FROM session_numbers WHERE session=$0",session).FirstOrDefault();
        if(old!=null)
        {
            if((long)old[2]!<=start)return;
            RemoveNumber(session,old);
        }
        var day=Day(start,start==u.At?offset:OffsetAt(start,offset));
        var preceding=(long?)One("""
            SELECT serial FROM session_numbers WHERE source=$0 AND day=$1 AND started<=$2
            ORDER BY started DESC,rowid DESC LIMIT 1
            """,source,day,start)??0;
        Run("UPDATE session_numbers SET serial=serial+1 WHERE source=$0 AND day=$1 AND started>$2",source,day,start);
        Run("INSERT INTO session_numbers VALUES($0,$1,$2,$3,$4)",session,source,day,start,preceding+1);
    }
}
