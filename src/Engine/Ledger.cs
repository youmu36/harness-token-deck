using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Globalization;
using Deck.Sources;
using static Deck.Rules;

namespace Deck;

public record Source(string Name, string Root = "", long Since = 0, bool Visible = true, bool Paused = true, bool Reviewed = false,
    string? Version = null, string Status = "未启用", bool Behind = true, long Revision = 0, bool AutoGroup = false, string? GroupNotice = null, long CheckedAt = 0, string? BalanceProvider = null, string[]? ManualGroups = null);
public record ScanMetrics(bool Full,int Files,int Parsed,long Bytes,long DiscoveryMs,bool Behind);
public record Preferences(int Offset = 480, bool Dark = false, bool Countdown = true, bool Tray = true, bool Startup = false, int Interval = 2);
public sealed partial class Ledger : IDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static string Pack<T>(T item) => JsonSerializer.Serialize(item, Json);
    internal static T Unpack<T>(object? value) => JsonSerializer.Deserialize<T>((string)value!, Json) ?? throw new InvalidDataException();
    internal static string Id() => Guid.NewGuid().ToString("N");
    static Ledger() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());
    readonly SqliteConnection db;
    readonly FileStream lease;
    readonly FileStream? externalLease;
    public string DatabaseFolder {get;}
    public bool Fresh {get;}
    readonly Dictionary<string,string> oldSpellings=[];
    readonly TimeProvider time;
    readonly object gate = new();
    readonly string home;
    readonly LedgerSession session;
    public long Now => time.GetUtcNow().ToUnixTimeMilliseconds();
    public Ledger(string folder, TimeProvider? clock = null,Func<string,string>? unlock=null,bool desktop=false)
    {
        unlockKey=unlock;
        home = Path.GetFullPath(folder); Directory.CreateDirectory(home);
        lease = LockDatabase(home);
        time = clock ?? TimeProvider.System;
        try
        {
            var pointer=Path.Combine(home,"database.path");
            DatabaseFolder=File.Exists(pointer)?LocalPath(File.ReadAllText(pointer)):home;
            if(!DatabaseFolder.Equals(home,StringComparison.OrdinalIgnoreCase))
            {
                Require(File.Exists(Path.Combine(DatabaseFolder,"deck.sqlite")),"数据库目录不可用");
                externalLease=LockDatabase(DatabaseFolder);
            }
            db=new(new SqliteConnectionStringBuilder {DataSource=Path.Combine(DatabaseFolder,"deck.sqlite"),Pooling=false}.ToString());
            db.Open();
            session = new LedgerSession(db);
            var version = (long)One("PRAGMA user_version")!;
            Require(version is >=101 and <=SchemaVersion || version == 0 && (long)One("SELECT count(*) FROM sqlite_master")! == 0, "不支持的库格式");
            Require(!desktop || version==0 || version>=110,LegacyHelp);
            Fresh=version==0;
            if(version!=0)
            {
                CheckSchema(db,version);
                Require(One("PRAGMA quick_check") as string=="ok" && One("PRAGMA foreign_key_check")==null,"账本一致性检查失败");
                if(version<SchemaVersion)SaveRollback(version);
            }
            Run("PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;");
            if (version == 0) Write(() =>
            {
                Run(BaseSchema);
                foreach (var s in Rules.Sources) Put(s, new Source(s));
                Put("settings", new Preferences());
                foreach (var g in new[] { "待分组", "OpenAI", "Anthropic", "DeepSeek", "Google", "xAI" }) Run("INSERT INTO categories VALUES($0,(SELECT count(*) FROM categories))", g);
            });
            if (version < 102) Write(() =>
            {
                if (version == 101) MigrateBuckets();
                Run(Upgrade102);
            });
            if (version < 103) Write(MigrateGroups);
            if (version < 104) Write(MigrateReports);
            if (version < 105) Write(MigrateWallets);
            if (version < 106) Write(MigrateDiscovery);
            if (version < 107) Write(()=>Migrate107(version));
            if (version < 108) Write(Migrate108);
            if (version < 109) Write(Migrate109);
            if (version < 110) Write(Migrate110);
            if (version < 111) Write(()=>Run(Upgrade111));
            if (version < 112) Write(()=>Run(Upgrade112));
            if (version < 113) Write(()=>Run(Upgrade113));
            if(One("SELECT 1 FROM receipt_run WHERE state='running' LIMIT 1")!=null)Write(RecoverReceipts);
            if(One("SELECT v FROM config WHERE k='active-sync'") is string space)syncSpace=Unpack<string>(space);
            if(One("SELECT v FROM config WHERE k='model-spellings'") is string names)
                oldSpellings=Unpack<Dictionary<string,string>>(names);
            if(version<114)Write(UpgradeBooks);
            else if(One("SELECT 1 FROM config WHERE k='book-credit-ready'")==null)Write(RestoreDeviceCredit);
            if(version<115)Write(()=>Run(Upgrade115));
            booksReady=true;
            if(All.Any(s=>s.AutoGroup))Write(InvalidateMatches);
            // A pending import is resumable. An unconfirmed file selection has no live owner after restart.
            if(ImportDraft() is {} abandoned)Write(()=>ClearImportDraft(abandoned));
        }
        catch { Dispose(); throw; }
    }
    public void Dispose() { lock (gate) { foreach(var watch in discovery.Values)watch.Dispose(); discovery.Clear(); matchers=null; db?.Dispose(); externalLease?.Dispose(); lease.Dispose(); } }

    internal SqliteCommand Cmd(string sql, params object?[] args) => session.Cmd(sql,args);
    internal int Run(string sql, params object?[] args) => session.Run(sql,args);
    internal object? One(string sql, params object?[] args) => session.One(sql,args);
    internal List<object?[]> Rows(string sql, params object?[] args) => session.Rows(sql,args);
    IEnumerable<object?[]> StreamRows(string sql,CancellationToken cancel,params object?[] args) =>
        session.StreamRows(sql,cancel,args);
    T Find<T>(string table, string id) => One($"SELECT data FROM {table} WHERE id=$0", id) is string data ? Unpack<T>(data) : throw new InvalidDataException("记录已失效");
    public event Action? ScheduleChanged;
    void Write(Action action,bool schedule=false)
    {
        lock (gate) session.Execute(action);
        if(schedule)ScheduleChanged?.Invoke();
    }
    void Put<T>(string key, T item) => Run("INSERT OR REPLACE INTO config VALUES($0,$1)", key, Pack(item));
    T Config<T>(string key) => Unpack<T>(One("SELECT v FROM config WHERE k=$0", key));
    public Preferences Settings { get { lock (gate) return Config<Preferences>("settings"); } }
    public Source Get(string source) { lock (gate) { Require(Rules.Sources.Contains(source)); return Config<Source>(source); } }
    public Source[] All { get { lock (gate) return Rules.Sources.Select(Get).ToArray(); } }
    static bool Under(string path, string parent) => path.Equals(parent, StringComparison.OrdinalIgnoreCase) || path.StartsWith(Path.TrimEndingDirectorySeparator(parent) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    public event Action? Committed;
    long settlementRevision;
    public long SettlementRevision=>Interlocked.Read(ref settlementRevision);
    public event Action<string,string>? SessionStarted;
    public event Action<string>? AccountStarted;
    public event Action? ActivityChanged;
}
