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

    public async Task Run()
    {
        CostAndMetrics();
        await Scheduling();
        Collection();
        Retention();
        TimeBoundaries();
        ParserReplay();
        ReadBoundaries();
        ImportRecovery();
        await RemoteBalances();
        await RemoteFactors();
        Upgrade();
        Continuity.Run(dir,time,q,Assert,Reject);
        await PricingChecks.Run(dir,time,q,Assert,Reject);
        new FieldChecks(dir,time,Assert,Reject).Run();
        await ModelImportChecks.Run(dir,time,Assert,Reject);
        new RevisionChecks(dir,time,Assert,Reject).Run();
        new FeedbackChecks(dir,time,Assert,Reject).Run();
        CodexTimingChecks.Run(dir,Assert);
        FirstConversationChecks.Run(dir,Assert,Reject);
        StatisticsChecks.Run(dir,Assert);
        await AccountLoginChecks.Run(Assert);
        TrayChecks.Run(dir,time,Assert);
        await OptimizationChecks.Run(dir,time,Assert,Reject);
        new ReleaseChecks(dir,time,Assert,Reject).Run();
        new Ledger108Checks(dir,time,Assert,Reject).Run();
        await Ledger109Checks.Run(dir,Assert,Reject);
        WebFactorChecks.Run(Make("web-factors"),Assert,Reject);
        await ReportChecks.Run(Make("reports"),time,Assert,Reject);
        Console.WriteLine($"{checks} checks passed");
    }
}
