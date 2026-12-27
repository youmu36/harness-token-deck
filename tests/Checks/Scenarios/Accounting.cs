using Deck;
using Microsoft.Data.Sqlite;
using static System.IO.Path;

sealed partial class CheckSuite
{
    void CostAndMetrics()
    {
        var totals = new Totals(); totals.Add(new(100,90,0,100),1000,null,null); totals.Add(new(900,0,0,90),9000,null,null);
        Assert(totals.Rate == 9 && totals.Tps == 19 && totals.Unknown == 2, "weighted metrics");
        Assert(q.Cost(new(900000,800000,0,100000),1) == 1.36m, "standard workload");
        Assert((q with { Final = true }).Cost(new(1000000,0,300000,0),3) == 1.7m, "cache creation and final price");
        Assert(q.Cost(new(100,null,0,1),1) == null && q.Cost(new(100,0,0,1),0) == 0, "unknown vs free");
        var tier = q with {Threshold=1000000,Above=new Rates(3,2,1,1),StartMinute=1380,EndMinute=120,Peak=new Rates(5,4,3,2)};
        Assert(tier.Cost(new(1000000,0,0,0),1,120)==2 && tier.Cost(new(1000001,0,0,0),1,121)==3.000003m && tier.Cost(new(1000000,0,0,0),1,0)==5 && tier.Cost(new(1000000,0,0,0),1)==null,"strict tier and overnight pricing");
    }

    void Retention()
    {
        using (var db = new Ledger(Make("retention"), time))
        {
            var live = Make("live"); db.Configure("WorkBuddy",live,true,false,true);
            db.Create(new("x","X","USD"),10); db.Model("m","待分组",q);
            var v=db.Publish("x","v",1,["m"]); db.Switch("WorkBuddy",v.Id);
            var history = db.PublishedStats(new()); var analysis = db.PublishedStats(new(Analysis:true,IncludeToday:true));
            Assert(history.From=="2026-12-09" && history.To=="2026-12-15" && analysis.From=="2026-12-10" && analysis.To=="2026-12-16", "distinct analysis and history dates");
            var at = db.Now;
            void Insert(string id,long ms) => db.Live("WorkBuddy",new(id,"session","m",ms,new(900000,800000,0,100000),5000));
            db.Run("CREATE TEMP TRIGGER fail_checkpoint BEFORE INSERT ON checkpoints BEGIN SELECT RAISE(ABORT,'test'); END");
            Reject(()=>Insert("a",at),"checkpoint failure");
            Assert(db.WalletOf("x").Balance==10 && (long)db.One("SELECT count(*) FROM seen")! == 0, "fact, wallet and cursor rollback");
            db.Run("DROP TRIGGER fail_checkpoint"); Insert("a",at); Insert("b",at+60000); time.Step(120);
            var p = db.Preview(new("WorkBuddy",v.Id,From:at,Until:at+60000));
            Assert(p.Count==0 && p.Skipped==1, "minute is half open, no-op skipped");
            db.Model("m","待分组",null); Assert(db.Compare(v.Id,"m",new(900000,800000,0,100000))==1.36m,"frozen version after quote removal");
            db.Save(db.Settings with { Offset=-420 }); Insert("late",at+1);
            Assert((long)db.One("SELECT count(*) FROM facts WHERE day='2026-12-16'")! == 3, "original timezone on late response");
            db.Save(db.Settings with { Offset=480 });
            var f = new Filter(Mode:"month",Month:"2026-12",Hours:true,DetailDay:"2026-12-16",IncludeToday:true);
            var before = db.PublishedStats(f).Total; time.Step(8*86400); db.Scan();
            Assert((long)db.One("SELECT count(*) FROM facts")! == 0 && db.PublishedStats(f).Hours.Count==1,"hour retention");
            time.Step(23*86400); db.Scan(); Insert("a",at);
            var after = db.PublishedStats(f);
            Assert(after.Hours.Count==0 && after.Total.Total == before.Total && after.Total.Cost["USD"]==4.08m && after.Total.Components.Sum()==4.08m && after.Total.Tps==before.Tps && after.Total.Rate==before.Rate, "daily retention, preserved identity and weighted evidence");
        }
    }

    void TimeBoundaries()
    {
        time.Set("2026-12-09T23:50:00+08:00");
        using (var db = new Ledger(Make("edges"),time))
        {
            var path = Make("input");
            foreach (var s in new[]{"Codex","WorkBuddy"}) db.Configure(s,path,true,false,true);
            db.Create(new("a","USD","USD"),9007199254740993.0123456789m);
            db.Create(new("b","other","USD"),20);
            db.Model("m","待分组",q);
            var a = db.Publish("a","v",1,["m"]); var b = db.Publish("b","v",2,["m"]);
            db.Switch("Codex",a.Id); db.Switch("WorkBuddy",a.Id);
            void Add(string id,string source="Codex",bool missing=false) => db.Live(source,new(id,"raw","m",db.Now,missing?new(10000,null,0,900):new(100,90,0,100),missing?9000:1000),"x");
            Add("old"); time.Step(900); Add("new"); time.Step(60); Add("unknown",missing:true);
            var first = db.Branches("Codex").Last(); var last = db.Branches("Codex").First();
            time.Set("2026-12-16T10:00:00+08:00");
            var branches=db.Branches("Codex");
            Assert(first.Session==last.Session && !branches.Last().Eligible && branches.First().Eligible,"P-03 per-branch eligibility");
            Reject(()=>db.Preview(new("Codex",b.Id,[first.Id,last.Id])),"reject mixed scope");
            var subset=db.PublishedStats(new(Analysis:true,IncludeToday:true)).Groups[a.GroupId].Priced;
            Assert(subset is { Count:1, Rate:90, Tps:100, Total:200 },"A-03 only priced observations contribute");
            var stale=db.Preview(new("Codex",b.Id,[last.Id]));
            var p=db.Preview(new("Codex",b.Id,[last.Id]));
            db.Confirm(p.Id); Reject(()=>db.Confirm(stale.Id),"P-04 changed old value");
            Assert(!db.PublishedStats(new(Analysis:true,IncludeToday:true)).Groups[a.GroupId].Cost.ContainsKey("USD"),"last priced member removed does not invent free usage");
            var before=db.WalletOf("a").Balance;
            db.Fund("large","a",.1m,.2m,68.000000001m,"CNY");
            Reject(()=>db.Adjust("a",before,0),"stale calibration rejected");
            Assert(db.WalletOf("a").Balance==before+.3m,"decimal adjustment and payment");
            var report=db.Wallets();
            Assert(report.Overview.Single(x=>x.Currency=="CNY") is {Balance:null,Day:null,Month:null,Paid:68.000000001m}
                && report.Overview.Single(x=>x.Currency=="USD") is {Day:null, Paid:null, MonthMissing:1},"W-04 payment-only currency has no quota");
            var file=Combine(dir,"incompatible.deck");
            db.Backup(file);
            using(var broken = new SqliteConnection($"Data Source={file};Pooling=False"))
            {
                broken.Open();using var cmd=broken.CreateCommand();cmd.CommandText="DROP TABLE audit";cmd.ExecuteNonQuery();
            }
            Reject(()=>Ledger.Restore(file,Combine(dir,"rejected")),"incompatible structure");
            Assert(!Directory.EnumerateDirectories(dir,"rejected*").Any(),"no staging residue on restore failure");
            Add("one"); time.Step(240); Add("two","WorkBuddy"); time.Step(240); db.Scan();
            Assert(db.Movements("a").Count(m=>m.Kind=="本地消费")==2,"W-02 settled Codex branches despite active WorkBuddy");
            time.Step(240);
            File.WriteAllLines(Combine(path,"backlog.jsonl"),Enumerable.Range(1,501).Select(n=>
                $$$$"""{"sessionId":"s","id":"w{{{{n}}}}","requestModelId":"other","timestamp":1788220801000,"providerData":{"rawUsage":{"prompt_tokens":25,"completion_tokens":10}}}"""));
            db.Scan();Assert(db.Get("WorkBuddy").Behind && db.Movements("a").Count(m=>m.Kind=="本地消费")==2 && db.Movements("b").Length==1,"W-02 backlog limited to provider");
            db.Scan();db.Scan();
            Assert(db.Movements("a").Count(m=>m.Kind=="本地消费")==3,"W-02 settle once per branch");
        }
    }

    void Upgrade()
    {
        var legacy=Make("legacy");
        using (var db = new Ledger(legacy,time))
        {
            var input="m,USD,1000000,2,10,,";
            Assert(db.BatchQuotes(input+"\nbad",false).Last().Error!=null && db.One("SELECT 1 FROM models")==null,"batch validation is read-only");
            Reject(()=>db.BatchQuotes(input+"\nbad",true),"batch quote error prevents partial import");
            Assert(db.BatchQuotes(input,true).Single().Quote!.Prices is {Read:null,Write:0},"batch unknown vs zero");
            db.Create(new("old","兼容账本","USD"),100);
            Scenario.Downgrade(db,101);
        }
        using(var db = new Ledger(legacy,time))
            Assert((long)db.One("PRAGMA user_version")! == Ledger.SchemaVersion && db.WalletOf("old").Balance==100,"101 upgrade preserves ledger");
    }

    void RemoteConsumption()
    {
        var clock=new ManualClock();
        clock.Set("2026-12-20T09:00:00+08:00");
        var path=Make("device-consumption");
        const string source="Codex", provider="site";
        using(var db=new Ledger(path,clock))
        {
            db.Create(new(provider,"Site","USD"),100);
            var account=db.Bind(provider,"New API","https://example.invalid","1");
            db.Configure(source,Make("device-input"),true,false,true);
            db.Model("free","待分组",new("USD",1,new(0,0,0,0)));
            db.Switch(source,db.Publish(provider,"group",1,["free"]).Id);
            db.Scan();
            db.Observe(account,new(db.Now,100,10));
            clock.Step(10);db.Observe(account,new(db.Now,98,12));
            Assert(db.Remote(provider)?.Period?.Debit==2 && db.Observations(provider).Length==1,
                "remote decrease stays pending until a stable reading");
        }
        using var book=new Ledger(path,clock);
        var binding=book.Remote(provider)!;
        void Read(decimal balance,decimal? used)
        {
            clock.Step(30);
            book.Observe(binding,new(book.Now,balance,used));
        }
        Evidence Latest()=>book.Observations(provider).First().Observation;
        Read(98,12);Read(98,12);
        var first=Latest();
        var statement=(Funds[])book.Statement(provider,first.Day,true,0);
        var day=book.DiaryMonth(provider,"2026-12",true).Single();
        Assert(statement.Length==2 && statement[0].Observation is {Debit:2,SuspectedOtherDevice:true} &&
            day is {SuspectedOtherDevice:2,Expense.Amount:2},"remote-only spend survives restart and posts exactly once");
        Assert(book.WalletOf(provider) is {Balance:100,Spent:0} && book.Movements(provider).Length==0 &&
            book.DiaryMonth(provider,"2026-12",false).Length==0,"remote-only spend never touches local ledger");
        void Local(string key,string model,long at)=>book.Live(source,new(key,key,model,at,new(10,0,0,1)));
        Local("late","free",first.At);
        Assert(Latest().SuspectedOtherDevice==false &&
            book.DiaryMonth(provider,"2026-12",true).Single() is {SuspectedOtherDevice:0,Expense.Amount:2},
            "late free usage at right boundary retires hint without changing remote spend");
        clock.Step(500);book.Scan();
        Read(98,12);
        Local("edge","free",book.Now);
        Read(97,13);clock.Step(500);book.Scan();Read(97,13);
        Assert(Latest() is {Debit:1,SuspectedOtherDevice:true},"left boundary belongs to the preceding remote period");
        clock.Step(1);Local("missing","unpriced",book.Now);
        Read(94,16);clock.Step(500);book.Scan();Read(94,16);
        Assert(Latest() is {Debit:3,SuspectedOtherDevice:false},"simultaneous usage suppresses hint even without a price");
        Read(94,1);
        Assert(Latest() is {Debit:null,SuspectedOtherDevice:null},"counter reset is not consumption");
        binding=book.Bind(provider,"sub2api","https://example.invalid",null);
        Read(94,null);Read(93.5m,null);Read(93.5m,null);
        Assert(Latest() is {Net:-.5m,Debit:null,SuspectedOtherDevice:true} &&
            book.DiaryMonth(provider,"2026-12",true).Single() is {SuspectedOtherDevice:1.5m,Expense.Amount:6.5m},
            "balance-only estimates are labelled and accumulated separately from exact consumption");
        book.Switch(source,null);clock.Step(1);Local("unassigned","m",book.Now);
        Read(92,null);Read(92,null);
        Assert(Latest().SuspectedOtherDevice==false,"unknown local routing is not proof of other-device use");
        Read(93.4m,null);Read(93.4m,null);
        Assert(Latest().SuspectedOtherDevice!=true,"credit rounding alone is not a device signal");
        clock.Step(10*86400);book.Summarize();book.Compact();
        Assert(book.DiaryMonth(provider,"2026-12",true).Single().SuspectedOtherDevice==1.5m,
            "retention cannot turn previous local activity into foreign spend");
    }
}
