using Deck;
using Deck.Sources;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using ZstdSharp;
using static System.IO.Path;

sealed partial class CheckSuite(bool legacySQLite)
{
    readonly string dir = Combine(GetFullPath(".verify"), "case-" + Guid.NewGuid().ToString("N"));
    string Make(string name) => Directory.CreateDirectory(Combine(dir, name)).FullName;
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
    readonly ManualClock time = new ManualClock();
    readonly Quote q = new Quote("USD", 1000000, new(2, .2m, 1, 10));
    string files => Combine(dir,"range");

    public async Task Run()
    {
        await Scheduling();
        Collection();
        Retention();
        TimeBoundaries();
        ParserReplay();
        ImportRecovery();
        await RemoteBalances();
        await RemoteFactors();
        Upgrade();
        Directory.CreateDirectory(dir);
        Continuity.Run(dir,time,q,Assert,Reject);
        await PricingChecks.Run(dir,time,q,Assert,Reject);
        FieldChecks.Run(dir,time,Assert,Reject);
        await ModelImportChecks.Run(dir,time,Assert,Reject);
        RevisionChecks.Run(dir,time,Assert,Reject);
        FeedbackChecks.Run(dir,time,Assert,Reject);
        CodexTimingChecks.Run(dir,Assert);
        FirstConversationChecks.Run(dir,Assert,Reject);
        StatisticsChecks.Run(dir,Assert);
        await NewApiChecks.Run(Assert);
        TrayChecks.Run(dir,time,Assert);
        await OptimizationChecks.Run(dir,time,Assert,Reject);
        ReleaseChecks.Run(dir,time,Assert,Reject);
        Ledger108Checks.Run(dir,time,Assert,Reject);
        await Ledger109Checks.Run(dir,Assert,Reject);
        WebFactorChecks.Run(Make("web-factors"),Assert,Reject);
        await ReportChecks.Run(Make("reports"),time,Assert,Reject);
        Console.WriteLine($"{checks} checks passed");
    }
}
