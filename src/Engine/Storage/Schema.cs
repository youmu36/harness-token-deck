using Microsoft.Data.Sqlite;
using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    const string BaseSchema = """
                    CREATE TABLE config(k TEXT PRIMARY KEY,v TEXT NOT NULL);
                    CREATE TABLE checkpoints(source TEXT,path TEXT,data TEXT,PRIMARY KEY(source,path));
                    CREATE TABLE categories(name TEXT PRIMARY KEY,position INTEGER);
                    CREATE TABLE models(name TEXT PRIMARY KEY,category TEXT,quote TEXT);
                    CREATE TABLE providers(id TEXT PRIMARY KEY,data TEXT);
                    CREATE TABLE wallets(id TEXT PRIMARY KEY REFERENCES providers(id),data TEXT);
                    CREATE TABLE versions(id TEXT PRIMARY KEY,data TEXT);
                    CREATE TABLE switches(source TEXT,at INTEGER,version TEXT);
                    CREATE INDEX switch_time ON switches(source,at);
                    CREATE TABLE movements(id TEXT PRIMARY KEY,provider TEXT,day TEXT,data TEXT);
                    CREATE TABLE branches(id INTEGER PRIMARY KEY,source TEXT,raw TEXT,session TEXT,number INTEGER,first INTEGER,last INTEGER,day TEXT,model TEXT);
                    CREATE INDEX active ON branches(source,raw,last);
                    CREATE INDEX recent ON branches(source,last);
                    CREATE TABLE seen(source TEXT,identity TEXT,PRIMARY KEY(source,identity));
                    CREATE TABLE facts(id INTEGER PRIMARY KEY AUTOINCREMENT,source TEXT,at INTEGER,day TEXT,branch INTEGER,model TEXT,provider TEXT,version TEXT,amount TEXT,settled INTEGER DEFAULT 0,data TEXT);
                    CREATE INDEX window ON facts(source,at);
                    CREATE INDEX retention ON facts(day);
                    CREATE INDEX book_day ON facts(source,day);
                    CREATE INDEX session_branches ON branches(session);
                    CREATE INDEX pending ON facts(provider,settled,at);
                    CREATE INDEX sessions ON facts(branch,at);
                    CREATE INDEX missing ON facts(model,amount);
                    CREATE TABLE buckets(day TEXT,hour INTEGER,source TEXT,model TEXT,provider TEXT,version TEXT,history INTEGER,data TEXT,
                        PRIMARY KEY(day,hour,source,model,provider,version,history));
                    CREATE TABLE changes(audit TEXT,fact INTEGER,before TEXT,after TEXT);
                    CREATE TABLE audit(id TEXT PRIMARY KEY,data TEXT);
                    PRAGMA user_version=101;
                    """;
    const string Upgrade102 = """
        CREATE INDEX money_day ON movements(provider,day);
        CREATE INDEX bucket_provider ON buckets(provider,day,history);
        CREATE TABLE imports(source TEXT PRIMARY KEY,data TEXT NOT NULL);
        CREATE TABLE evidence(id TEXT PRIMARY KEY,provider TEXT,binding TEXT,day TEXT,data TEXT NOT NULL);
        CREATE INDEX evidence_account ON evidence(provider,binding,day);
        PRAGMA user_version=102;
        """;

    const string Upgrade103 = """
        CREATE TABLE codex_pairs(fact INTEGER PRIMARY KEY,signature TEXT NOT NULL,snapshot TEXT UNIQUE,response TEXT UNIQUE);
        CREATE INDEX codex_signature ON codex_pairs(signature);
        CREATE TABLE price_groups(id TEXT PRIMARY KEY,provider TEXT NOT NULL REFERENCES providers(id),data TEXT NOT NULL);
        CREATE INDEX group_provider ON price_groups(provider);
        CREATE INDEX evidence_period ON evidence(provider,day);
        CREATE INDEX movement_page ON movements(provider);
        CREATE INDEX evidence_page ON evidence(provider);
        CREATE TABLE actuals(id TEXT PRIMARY KEY,provider TEXT NOT NULL,start INTEGER,finish INTEGER,data TEXT NOT NULL);
        CREATE INDEX actual_range ON actuals(provider,start,finish);
        PRAGMA user_version=103;
        """;

    const string Upgrade104 = """
        CREATE TABLE price_history(seq INTEGER PRIMARY KEY,version TEXT NOT NULL UNIQUE REFERENCES versions(id),group_id TEXT NOT NULL REFERENCES price_groups(id));
        CREATE INDEX group_history ON price_history(group_id,seq);
        CREATE TABLE remote_reports(id TEXT PRIMARY KEY,provider TEXT NOT NULL,data TEXT NOT NULL);
        CREATE INDEX report_page ON remote_reports(provider);
        CREATE INDEX last_activity ON branches(last);
        CREATE INDEX branch_pending ON facts(source,branch) WHERE settled=0 AND amount IS NOT NULL;
        PRAGMA user_version=104;
        """;

    const string Upgrade105="""
        CREATE TABLE calibrations(id TEXT PRIMARY KEY,provider TEXT NOT NULL,start INTEGER,finish INTEGER,data TEXT NOT NULL);
        CREATE INDEX calibration_range ON calibrations(provider,start,finish);
        CREATE INDEX provider_time ON facts(provider,at) WHERE branch IS NOT NULL;
        PRAGMA user_version=105;
        """;

    const string Upgrade106="""
        CREATE TABLE import_files(job TEXT,position INTEGER,data TEXT NOT NULL,PRIMARY KEY(job,position)) WITHOUT ROWID;
        CREATE TABLE reprice_members(id INTEGER PRIMARY KEY,original TEXT NOT NULL);
        CREATE TABLE file_stamps(source TEXT,path TEXT,identity TEXT,modified INTEGER,length INTEGER,PRIMARY KEY(source,path)) WITHOUT ROWID;
        PRAGMA user_version=106;
        """;

    static void CheckSchema(SqliteConnection actual, long version)
    {
        static string[] Schema(SqliteConnection conn)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT sql FROM sqlite_master WHERE substr(name,1,7)<>'sqlite_' ORDER BY name";
            using var reader = cmd.ExecuteReader();
            List<string> definitions = [];
            // SQLite retains the source file's line endings inside multi-line CREATE statements.
            // Compare the complete definitions, tolerating only CRLF vs LF between builds.
            while (reader.Read()) definitions.Add(reader.GetString(0).Replace("\r\n","\n"));
            return definitions.ToArray();
        }
        using var expected = new SqliteConnection("Data Source=:memory:");
        expected.Open();
        using var create = expected.CreateCommand();
        create.CommandText = BaseSchema + (version >= 102 ? Upgrade102 : "") + (version >= 103 ? Upgrade103 : "") + (version >= 104 ? Upgrade104 : "") + (version >= 105 ? Upgrade105 : "") + (version >= 106 ? Upgrade106 : "") + (version>=107?Upgrade107:"") + (version>=108?Upgrade108:"") + (version>=109?Upgrade109:"") + (version>=110?Upgrade110:"") + (version>=111?Upgrade111:"") + (version>=112?Upgrade112:"") + (version>=113?Upgrade113:"") + (version>=114?Upgrade114:"") + (version>=115?Upgrade115:"");
        create.ExecuteNonQuery();
        Require(Schema(expected).SequenceEqual(Schema(actual)), "账本结构不兼容");
    }
}
