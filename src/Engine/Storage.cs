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

    void MigrateDiscovery()
    {
        Run(Upgrade106);
        foreach(var row in Rows("SELECT source,data FROM imports"))
        {
            var legacy=Unpack<LegacyJob>(row[1]);
            SaveBoundaries(legacy.Plan.Id,legacy.Files,start:legacy.Plan.Index);
            Run("UPDATE imports SET data=$0 WHERE source=$1",Pack(new ImportJob(legacy.Plan,legacy.Source,legacy.Cursor)),row[0]);
        }
        foreach(var row in StreamRows("SELECT source,path,data FROM checkpoints WHERE source!='Zcode'",default))
        {
            var stamp=Unpack<FileStamp>(row[2]);
            StoreStamp((string)row[0]!, (string)row[1]!,stamp);
        }
    }

    void MigrateWallets()
    {
        Run(Upgrade105);
        // Old remote receipts were counted separately and did not affect the local opening balance.
        foreach(var row in Rows("SELECT data FROM movements WHERE id LIKE 'remote:%'"))
        {
            var m=Unpack<Movement>(row[0]);
            if(m.Synced)continue;
            var w=WalletOf(m.Provider);
            SaveWallet(m.Provider,w with {Credit=w.Credit+m.Credit,Gift=w.Gift+m.Gift,Adjust=w.Adjust-m.Credit-m.Gift});
        }
        Run("DELETE FROM movements WHERE id LIKE 'period:%'");
        foreach(var row in Rows("SELECT k,v FROM config WHERE k LIKE 'mark:%'"))
            if(Unpack<Marker>(row[1]).Kind=="观测偏差")
            {
                Run("DELETE FROM remote_reports WHERE id=$0",((string)row[0]!)[5..]);
                Run("DELETE FROM config WHERE k=$0",row[0]);
            }
        // No legacy category for a residual balance fluctuation survives on the statement.
        foreach(var row in Rows("SELECT data FROM remote_reports"))
        {
            var e=Unpack<Evidence>(row[0]);
            if(e.Kind!="静默汇总")continue;
            if(e.Debit>0)Run("UPDATE remote_reports SET data=$0 WHERE id=$1",Pack(e with {Net=null}),e.Id);
            else if(e.Debit!=null || e.Net is not <0)Run("DELETE FROM remote_reports WHERE id=$0",e.Id);
        }
    }

    void MigrateReports()
    {
        Run(Upgrade104);
        // Retain all raw endpoints. Surface old baselines and classified receipts separately.
        foreach(var row in StreamRows("SELECT data FROM evidence ORDER BY rowid",default))
        {
            var e=Unpack<Evidence>(row[0]);
            if(e.Net is >0 and <1 && MarkOf(e.Id) is { Kind:"充值",Paid:null,Note:null,Link:null } &&
                One("SELECT data FROM movements WHERE id=$0","remote:"+e.Id) is string json &&
                Unpack<Movement>(json) is { Kind:"远程充值",Paid:null,Note:null } m && m.Credit==e.Net)
                Put("small:"+e.Id,e.Provider);
            if(e.From==e.At || e.Net>0)
                ReportObservation(e,e.From==e.At?"初始基线":"历史净增加");
        }
        foreach(var row in StreamRows("SELECT id,data FROM versions ORDER BY rowid",default))
            Run("INSERT INTO price_history(version,group_id) VALUES($0,$1)",row[0],Unpack<Edition>(row[1]).GroupId);
        foreach(var source in All.Where(s=>s.Version!=null))
        {
            var v=Version(source.Version!);
            var latest=LatestId(v.GroupId);
            if(latest!=null && latest!=v.Id) SelectVersion(source,latest,Now);
        }
        foreach(var row in Rows("SELECT k,v FROM config WHERE k LIKE 'ratio:%'"))
            if(Unpack<FactorLink>(row[1]).Binding=="public") Run("DELETE FROM config WHERE k=$0",row[0]);
    }

    void MigrateGroups()
    {
        Run(Upgrade103);
        foreach (var family in Editions().GroupBy(e => (e.Provider, e.Group)))
        {
            var group = new PriceGroup(Id(), family.Key.Provider, family.Key.Group);
            SaveGroup(group);
            foreach (var v in family) Run("UPDATE versions SET data=$0 WHERE id=$1", Pack(v with { GroupId=group.Id,ProviderName=Find<Provider>("providers",v.Provider).Name }), v.Id);
        }
        foreach (var row in Rows("SELECT v FROM config WHERE k LIKE 'actual:%'"))
            StoreActual(Unpack<Reconciliation>(row[0]));
        Run("DELETE FROM config WHERE k LIKE 'actual:%'");
    }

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
        create.CommandText = BaseSchema + (version >= 102 ? Upgrade102 : "") + (version >= 103 ? Upgrade103 : "") + (version >= 104 ? Upgrade104 : "") + (version >= 105 ? Upgrade105 : "") + (version >= 106 ? Upgrade106 : "") + (version>=107?Upgrade107:"") + (version>=108?Upgrade108:"") + (version>=109?Upgrade109:"");
        create.ExecuteNonQuery();
        Require(Schema(expected).SequenceEqual(Schema(actual)), "账本结构不兼容");
    }

    void MigrateBuckets()
    {
        long cursor = 0;
        while (true)
        {
            var rows = Rows("SELECT rowid,day,hour,source,model,version,history,data FROM buckets WHERE rowid>$0 ORDER BY rowid LIMIT 256", cursor);
            if (rows.Count == 0) return;
            foreach (var r in rows)
            {
                cursor = (long)r[0]!;
                var t = Unpack<Totals>(r[7]);
                if (t.Unknown == t.Count) t.Cost.Clear();
                else if (t.Unknown == 0) t.Priced = Unpack<Totals>(r[7]);
                else
                {
                    // A compressed mixed bucket cannot supply priced-only timings by inference.
                    var subset = new Totals();
                    foreach (var item in Rows("""
                        SELECT data FROM facts WHERE day=$0 AND source=$1 AND model=$2 AND version=$3
                        AND (branch IS NULL)=$4 AND amount IS NOT NULL
                        """, r[1], r[3], r[4], r[5], r[6]))
                    {
                        var f = Unpack<Fact>(item[0]);
                        if ((long)r[2]! == -1 || Local(f.U.At,f.Offset).Hour == (long)r[2]!) subset.Merge(Single(f));
                    }
                    if (subset.Count == t.Count - t.Unknown) t.Priced = subset;
                }
                Run("UPDATE buckets SET data=$0 WHERE rowid=$1",Pack(t),cursor);
            }
        }
    }

    static string LocalPath(string path)
    {
        Require(Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\") && !path.StartsWith("//"), "请选择本机绝对路径");
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        Require(path.Length > 3 && !path.AsSpan(3).Contains(':'));
        for (var parent = Directory.GetParent(path); parent != null; parent = parent.Parent)
            Require(parent.Exists && !parent.Attributes.HasFlag(FileAttributes.ReparsePoint), "目录不存在或包含链接");
        if (Path.Exists(path)) Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), "不支持链接");
        return path;
    }
}
