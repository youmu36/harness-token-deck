using Deck;
using Deck.Sources;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using ZstdSharp;
using static System.IO.Path;

sealed partial class CheckSuite
{
    async Task Scheduling()
    {
        int reads = 0;
        using var signal = new ManualResetEventSlim(true);
        await using (var clock = new ScanClock(time, _ => { Interlocked.Increment(ref reads); signal.Wait(); return "ok"; }))
        {
            clock.Request(false); await clock.Completion;
            time.Step(8); clock.Request(false); Assert(reads == 1, "no early scan");
            time.Step(10); var r = clock.Request(); await clock.Completion; time.Step(.4);
            Assert(clock.Request().Deadline == r.Deadline && reads == 2, "manual debounce");
            time.Step(11.6); clock.Request(false); Assert(reads == 2, "cancel old deadline");
            time.Step(18); signal.Reset(); var due = clock.Request(false); time.Step(2);
            var duplicate = clock.Request(); signal.Set(); await clock.Completion;
            Assert(reads == 3 && due == duplicate, "single flight");
        }
        var totals = new Totals(); totals.Add(new(100,90,0,100),1000,null,null); totals.Add(new(900,0,0,90),9000,null,null);
        Assert(totals.Rate == 9 && totals.Tps == 19 && totals.Unknown == 2, "weighted metrics");
        Assert(q.Cost(new(900000,800000,0,100000),1) == 1.36m, "standard workload");
        Assert((q with { Final = true }).Cost(new(1000000,0,300000,0),3) == 1.7m, "cache creation and final price");
        Assert(q.Cost(new(100,null,0,1),1) == null && q.Cost(new(100,0,0,1),0) == 0, "unknown vs free");
    }
}
