using Microsoft.Data.Sqlite;
using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    const string Upgrade107="""
        CREATE TABLE session_slots(session TEXT PRIMARY KEY,slot INTEGER NOT NULL) WITHOUT ROWID;
        CREATE TABLE route_proof(fact INTEGER PRIMARY KEY,version TEXT NOT NULL,tag TEXT,verified INTEGER);
        CREATE TABLE dirty(id INTEGER PRIMARY KEY AUTOINCREMENT,day TEXT,source TEXT,model TEXT,provider TEXT,version TEXT,history INTEGER,
            UNIQUE(day,source,model,provider,version,history));
        CREATE TABLE staged(day TEXT,source TEXT,model TEXT,provider TEXT,version TEXT,history INTEGER,hour INTEGER,data TEXT,
            PRIMARY KEY(day,source,model,provider,version,history,hour)) WITHOUT ROWID;
        CREATE TABLE published(day TEXT,source TEXT,model TEXT,provider TEXT,version TEXT,history INTEGER,hour INTEGER,data TEXT,
            PRIMARY KEY(day,source,model,provider,version,history,hour)) WITHOUT ROWID;
        CREATE INDEX report_model ON published(model,day,hour);
        CREATE INDEX dirty_day ON dirty(day);
        CREATE TABLE progress(day TEXT PRIMARY KEY,revision INTEGER,through INTEGER,official INTEGER) WITHOUT ROWID;
        CREATE TABLE speed_input(session TEXT,source TEXT,model TEXT,provider TEXT,group_id TEXT,first INTEGER,day TEXT,last INTEGER,
            output INTEGER,ms INTEGER,estimated INTEGER,rough INTEGER,missing INTEGER,
            PRIMARY KEY(session,source,model,provider,group_id)) WITHOUT ROWID;
        CREATE TABLE speed_dirty(session TEXT PRIMARY KEY,due INTEGER,day TEXT) WITHOUT ROWID;
        CREATE INDEX speed_due ON speed_dirty(due);
        CREATE TABLE speed_stage AS SELECT * FROM speed_input WHERE 0;
        CREATE INDEX staged_speed ON speed_stage(session);
        CREATE INDEX speed_day ON speed_dirty(day);
        CREATE INDEX published_day ON progress(official,day);
        CREATE INDEX adjustment_day ON movements(day);
        CREATE INDEX published_revision ON progress(revision);
        CREATE TABLE speed_daily AS SELECT * FROM speed_input WHERE 0;
        CREATE INDEX speed_date ON speed_daily(day,model);
        CREATE INDEX speed_session ON speed_daily(session);
        CREATE TABLE staged_sessions(session TEXT PRIMARY KEY) WITHOUT ROWID;
        CREATE TABLE published_adjustment(day TEXT,provider TEXT,amount TEXT,PRIMARY KEY(day,provider)) WITHOUT ROWID;
        PRAGMA user_version=107;
        """;

    void SaveRollback(long version)
    {
        var file=Path.Combine(DatabaseFolder,$"before-{version}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Id()}.sqlite");
        using var copy=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false}.ToString());
        copy.Open();db.BackupDatabase(copy);
        using var cmd=copy.CreateCommand();
        cmd.CommandText="PRAGMA journal_mode=DELETE";cmd.ExecuteNonQuery();
        cmd.CommandText="PRAGMA integrity_check";
        Require((string?)cmd.ExecuteScalar()=="ok","升级前副本未通过检查");
    }
    void Migrate107(long before)
    {
        Run(Upgrade107);
        if(before==0)return;
        Run("""
            INSERT INTO dirty(day,source,model,provider,version,history)
            SELECT DISTINCT day,source,model,provider,version,history FROM buckets;
            DELETE FROM config WHERE k LIKE 'serial:%';
            """);
        var links=Links();
        Run("DELETE FROM config WHERE k LIKE 'ratio:%'");
        foreach(var link in links)
        {
            if(link.GroupId is not {} id)continue;
            // A 106 group-name association has no authenticated token observation.
            bool unique=link.TokenId>0 && link.Checked>0 && link.Status=="已同步" &&
                links.Count(l=>SameAccount(FactorAccount(l)!,FactorAccount(link)!) && (l.TokenId==link.TokenId || l.Remote==link.Remote))==1;
            if(unique && unlockKey!=null && SecretRef(id) is {} key)
            {
                try
                {
                    RequireUnique(id,key);
                    var v=Version(LatestId(id)!);
                    if(v.Factor>0 && v.Group==link.Group && v.Provider==link.Provider && v.At<=link.Checked)
                    {
                        Put(FactorKey(link.Provider,link.Group),link with {VerifiedAt=link.Checked,VerifiedFactor=v.Factor,Revision=Id()});
                        continue;
                    }
                }
                catch { /* Missing or ambiguous local evidence must not enable billing. */ }
            }
            Put("review-link:"+id,"请重新核对远程密钥");
        }
        Run("DELETE FROM config WHERE k LIKE 'provider-routes:%'");
        // A retained fact is the only reliable source of a session sample.
        foreach(var row in StreamRows("SELECT data FROM facts ORDER BY id",default))
            SpeedContribution(Unpack<Fact>(row[0]),1);
        // Never use request-day throughput as a fallback for a cross-midnight session with retained facts.
        var first=One("SELECT min(day) FROM facts") as string;
        Put("legacy-through",first==null?DayAgo(0):DateOnly.Parse(first).AddDays(-1).ToString("yyyy-MM-dd"));
    }
}
