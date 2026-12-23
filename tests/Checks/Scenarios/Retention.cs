using Deck;
using Deck.Sources;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using ZstdSharp;
using static System.IO.Path;

sealed partial class CheckSuite
{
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
}
