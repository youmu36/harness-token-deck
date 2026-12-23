using Deck;
using Deck.Sources;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using ZstdSharp;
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
    }

    void Retention()
    {
        using (var db = new Ledger(Make("retention"), time))
        {
            time.Set("2026-12-16T00:00:00Z");
            var live = Make("live"); db.Configure("WorkBuddy",live,true,false,true);
            db.Create(new("x","X","USD"),10); db.Model("m","待分组",q);
            var v=db.Publish("x","v",1,["m"]); db.Switch("WorkBuddy",v.Id);
            var history = db.PublishedStats(new()); var analysis = db.PublishedStats(new(Analysis:true,IncludeToday:true));
            Assert(history.From=="2026-12-09" && history.To=="2026-12-15" && analysis.From=="2026-12-10" && analysis.To=="2026-12-16", "distinct analysis and history dates");
            var src = db.Get("WorkBuddy");
            var at = db.Now;
            void Insert(string id,long ms) => db.Commit(src,"fixture",new(new(),[new(id,"session","m",ms,new(900000,800000,0,100000),5000)],false,0),false,null);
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
            var line = "{\"sessionId\":\"s\",\"id\":\"k\",\"requestModelId\":\"model\",\"timestamp\":1788220801000,\"providerData\":{\"rawUsage\":{\"prompt_tokens\":25,\"completion_tokens\":10}}}";
            var path = Combine(live,"batch.jsonl"); File.WriteAllLines(path,Enumerable.Range(0,501).Select(i=>line.Replace("\"k\"",$"\"k{i}\"")));
            var frozen = Reader.Discover("WorkBuddy",live,default).Single(); File.AppendAllText(path,line+"\n");
            var batch = Reader.Read("WorkBuddy",frozen,new(),default);
            var tail = Reader.Read("WorkBuddy",frozen,batch.Cursor,default);
            Assert(batch.More && batch.Items.Count==500 && tail.Items.Count==1 && !tail.More,"bounded batch and fixed tail");
            var plan=db.Plan("WorkBuddy");
            try { db.Import(plan.Id,null,new CancellationToken(true)); throw new Exception("cancellation missing"); }
            catch(OperationCanceledException){Assert(true,"cancel backfill");}
            File.AppendAllText(path,"{\"sessionId\":"); var partial=Reader.Discover("WorkBuddy",live,default).Single();
            var last=Reader.Read("WorkBuddy",partial,tail.Cursor,default);
            Assert(last.Items.Count==1 && last.Cursor.Unchanged(partial) && last.Cursor.Position<partial.Length,"partial line does not use subsequent round budget");
            var tier = q with {Threshold=1000000,Above=new Rates(3,2,1,1),StartMinute=1380,EndMinute=120,Peak=new Rates(5,4,3,2)};
            Assert(tier.Cost(new(1000000,0,0,0),1,120)==2 && tier.Cost(new(1000001,0,0,0),1,121)==3.000003m && tier.Cost(new(1000000,0,0,0),1,0)==5 && tier.Cost(new(1000000,0,0,0),1)==null,"strict tier and overnight pricing");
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
            Assert((long)db.One("PRAGMA user_version")! == 109 && db.WalletOf("old").Balance==100,"101 upgrade preserves ledger");
    }
}
