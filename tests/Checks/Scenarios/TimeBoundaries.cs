using Deck;
using Deck.Sources;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using ZstdSharp;
using static System.IO.Path;

sealed partial class CheckSuite
{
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
            void Add(string id,string source="Codex",bool missing=false) => db.Commit(db.Get(source),"x",new(new(),
                [new(id,"raw","m",db.Now,missing?new(10000,null,0,900):new(100,90,0,100),missing?9000:1000)],false,0),false,null);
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
}
