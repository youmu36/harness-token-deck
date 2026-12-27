using Deck;
using Microsoft.Data.Sqlite;
using static System.IO.Path;

sealed partial class CheckSuite(bool legacySQLite)
{
    readonly string dir = Combine(GetFullPath(".verify"), "case-" + Guid.NewGuid().ToString("N"));
    string Make(string name) => Scenario.Folder(dir,name);
    static string Fixture(string name) => Combine(AppContext.BaseDirectory, "fixtures", name);
    int checks;
    void Assert(bool result, string title)
    {
        if (!result) throw new Exception("FAIL: " + title);
        Console.WriteLine($"{++checks} OK {title}");
    }
    void Reject(Action action, string title)
    {
        try { action(); } catch (Exception e) when (e is InvalidDataException or IOException or SqliteException) { Assert(true, title); return; }
        throw new Exception("Not rejected: " + title);
    }
    readonly ManualClock time = new();
    readonly Quote q = Scenario.Standard;

    public async Task Run(string? group=null)
    {
        var groups=new Dictionary<string,Func<Task>>
        {
            ["usage"]=()=>Sync(UsageChecks),
            ["wallet"]=WalletChecks,
            ["sync"]=()=>SyncChecks.Run(dir,Assert,Reject),
            ["accounts"]=AccountChecks,
            ["pricing"]=PriceChecks,
            ["reports"]=Reports,
            ["storage"]=()=>Sync(StorageChecks),
            ["scheduling"]=ClockChecks
        };
        if(group!=null && !groups.ContainsKey(group))
            throw new ArgumentException("Groups: "+string.Join(", ",groups.Keys));
        if(group!=null)Console.WriteLine("Selected checks: "+group);
        if(legacySQLite)
        {
            using var probe=new Ledger(Make("sqlite-version"));
            CheckVersion(probe);
        }
        if(group==null)
        {
            foreach(var run in groups.Values)await run();
        }
        else await groups[group]();
        Console.WriteLine($"{checks} checks passed");
    }

    static Task Sync(Action run) { run();return Task.CompletedTask; }

    void UsageChecks()
    {
        Collection();
        ParserReplay();
        ReadBoundaries();
        ImportRecovery();
        Continuity.Run(dir,time,q,Assert,Reject);
        new FeedbackChecks(dir,time,Assert,Reject).Run();
        CodexTimingChecks.Run(dir,Assert);
        FirstConversationChecks.Run(dir,Assert,Reject);
    }

    async Task WalletChecks()
    {
        ReceiptParsingChecks.Run(Assert,Reject);
        ReceiptReviewChecks.Run(dir,Assert,Reject);
        WalletHistoryChecks.Run(dir,Assert,Reject);
        WalletEvidenceChecks.Run(dir,Assert,Reject);
        WalletTransitionChecks.Run(dir,Assert,Reject);
        await RemoteBalances();
        RemoteConsumption();
        new FieldChecks(dir,time,Assert,Reject).Run();
        new RevisionChecks(dir,time,Assert,Reject).Run();
        new Ledger108Checks(dir,time,Assert,Reject).Run();
        await ReceiptChecks.Run(Make("deposits"),time,Assert,Reject);
    }

    async Task AccountChecks()
    {
        await AccountLoginChecks.Run(Assert);
        WebFactorChecks.Run(Make("web-factors"),Assert,Reject);
    }

    async Task PriceChecks()
    {
        CostAndMetrics();
        TimeBoundaries();
        await PricingChecks.Run(dir,time,q,Assert,Reject);
        await ModelImportChecks.Run(dir,time,Assert,Reject);
    }

    async Task Reports()
    {
        StatisticsChecks.Run(dir,Assert);
        SessionDetailChecks.Run(dir,Assert);
        await ReportChecks.Run(Make("reports"),time,Assert,Reject);
    }

    void StorageChecks()
    {
        time.Set("2026-12-16T00:00:00Z");
        Retention();
        Upgrade();
        new ReleaseChecks(dir,time,Assert,Reject).Run();
        Ledger109Checks.Run(dir,Assert,Reject);
        WalletStorageChecks.Run(dir,Assert,Reject);
    }

    async Task ClockChecks()
    {
        time.Set("2026-12-17T10:00:00+08:00");
        await Scheduling();
        await BalanceFailureChecks.Run(dir,Assert);
        await ReceiptSignalChecks.Run(dir,Assert);
        await RemoteFactors();
        TrayChecks.Run(dir,time,Assert);
        await OptimizationChecks.Run(dir,time,Assert,Reject);
    }

    void CheckVersion(Ledger db)
    {
        var sqliteVersion=(string)db.One("SELECT sqlite_version()")!;
        Console.WriteLine($"SQLite {sqliteVersion}");
        if(legacySQLite && Version.Parse(sqliteVersion)>=new Version(3,35))
            throw new Exception("Legacy SQLite was not loaded");
    }
}
