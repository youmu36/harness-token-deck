using Deck;

static class StatisticsChecks
{
    public static void Run(string root,Action<bool,string> check)
    {
        var time=new ManualClock();
        time.Set("2026-12-23T01:00:00Z");
        var date=new DateOnly(2026,12,23);
        using var db=new Ledger(Path.Combine(root,"stats-book"),time);
        db.Configure("Codex",Directory.CreateDirectory(Path.Combine(root,"stats-log")).FullName,true,false,true);
        db.Create(new("private-provider","Private","USD"),10);
        db.Model("m","待分组",new("USD",1,new(.1m,.02m,0,.3m)));
        var version=db.Publish("private-provider","private-group",1,["m"]);
        db.Switch("Codex",version.Id);
        void Add(string key,long? hit)
        {
            time.Step(1);
            db.Live("Codex",
                new(key,"hidden-session","m",db.Now,new(10,hit,0,5),200),"hidden-path");
        }
        Add("hidden-key",2);
        check(db.StatisticsFor(date)==null,"unpublished contributions never leak into daily snapshots");
        db.Summarize();
        var first=db.StatisticsFor(date)!;
        check(first.Rows.Single() is {Requests:1,Input:10,Read:2,Covered:10,TimedMilliseconds:200} row && row.Cost["USD"]==2.34m,
            "daily projection retains additive counts and exact prices");
        db.Switch("Codex",null);
        Add("hidden-key-2",null);
        check(db.StatisticsFor(date)!.Revision==first.Revision,"pending writes retain last published snapshot");
        db.Summarize();
        var next=db.StatisticsFor(date)!;
        check(next.Revision>first.Revision && first.Rows.Single().Requests==1 &&
            next.Rows.Single() is {Requests:2,Input:20,Covered:10,CacheSamples:1,UnknownPrice:1},
            "new revision replaces a complete day, retaining unknown cache evidence");
        var data=Ledger.Pack(next);
        check(!data.Contains("private-") && !data.Contains("hidden-") && !data.Contains(version.Id) &&
            Ledger.Pack(db.StatisticsFor(date))==data, "stable numeric export excludes identities and credentials");
        var branch=db.Branches("Codex").Single();
        var replacement=db.Publish("private-provider","new-rate",2,["m"]);
        var preview=db.Preview(new("Codex",replacement.Id,[branch.Id]));
        db.Confirm(preview.Id);
        db.Summarize();
        var repriced=db.StatisticsFor(date)!;
        check(repriced.Revision>next.Revision && repriced.Rows.Single() is {Requests:2,Input:20} updated &&
            updated.Cost["USD"]==4.68m && next.Rows.Single().Cost["USD"]==2.34m,
            "repricing replaces daily costs without adding usage or mutating an older snapshot");
        using var stop=new CancellationTokenSource();
        stop.Cancel();
        try { db.StatisticsFor(date,stop.Token);throw new Exception("expected cancellation"); }
        catch(OperationCanceledException){check(true,"daily projection observes cancellation");}
    }
}
