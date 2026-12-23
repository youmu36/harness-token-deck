using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    const string Upgrade108="""
        DROP TABLE session_slots;
        CREATE TABLE session_numbers(session TEXT PRIMARY KEY,source TEXT NOT NULL,day TEXT NOT NULL,started INTEGER NOT NULL,serial INTEGER NOT NULL);
        CREATE INDEX numbers_by_day ON session_numbers(source,day,started);
        CREATE TABLE manual_routes(session TEXT NOT NULL,at INTEGER NOT NULL,version TEXT);
        CREATE INDEX manual_time ON manual_routes(session,at);
        CREATE TABLE remote_days(id TEXT PRIMARY KEY REFERENCES remote_reports(id) ON DELETE CASCADE,provider TEXT NOT NULL,day TEXT NOT NULL);
        CREATE INDEX remote_day ON remote_days(provider,day);
        PRAGMA user_version=108;
        """;

    void Migrate108()
    {
        Run(Upgrade108);
        // The speed input retains earlier request starts even after fact compaction.
        var rows=StreamRows("""
            WITH starts AS (
                SELECT b.session,b.source,b.first,b.day,b.id FROM branches b WHERE b.number=1
                UNION ALL
                SELECT s.session,s.source,s.first,s.day,b.id FROM speed_input s JOIN branches b USING(session) WHERE b.number=1
            )
            SELECT session,source,min(first),day,id FROM starts GROUP BY session ORDER BY source,day,min(first),id
            """,default);
        string? source=null,day=null;
        long serial=0;
        foreach(var row in rows)
        {
            if(source!=row[1] as string || day!=row[3] as string)serial=0;
            source=(string)row[1]!;day=(string)row[3]!;
            Run("INSERT INTO session_numbers VALUES($0,$1,$2,$3,$4)",row[0],source,day,row[2],++serial);
        }
        foreach(var row in StreamRows("SELECT data FROM remote_reports",default))
            IndexReport(Unpack<Evidence>(row[0]));
        foreach(var s in All)
            Put(s.Name,s with {ManualGroups=!s.AutoGroup && s.Version!=null?[Version(s.Version).GroupId]:[]});
    }
}
