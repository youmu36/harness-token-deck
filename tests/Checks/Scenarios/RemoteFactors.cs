using Deck;
using Deck.Sources;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using ZstdSharp;
using static System.IO.Path;

sealed partial class CheckSuite
{
    async Task RemoteFactors()
    {
        using(var db=new Ledger(Make("ratios"),time))
        {
            db.Create(new("p","P","USD"),20);
            db.Bind("p","New API","https://example.invalid","42");
            db.Configure("Codex",files,true,false,true);
            db.Model("m","待分组",q);
            var v=db.Publish("p","standard",1,["m"]); db.Switch("Codex",v.Id);
            db.Link("p","standard","group",false);
            int requests=0;
            using var wait=new ManualResetEventSlim();
            await using var clock=new FactorClock(db,time,(_,_,_)=>{requests++;wait.Wait();return Task.FromResult(new SiteRatio("group",requests==1?.8m:0m));});
            await clock.Check("p","standard");Assert(requests==0,"R-03 disabled group");
            db.Link("p","standard","group",true);
            void Activity(string key)=>db.Commit(db.Get("Codex"),"x",new(new(),[new(key,"s","m",db.Now,new(1000000,0,0,0))],false,0),false,null);
            Activity("1");time.Step(1);
            var first=clock.Check("p","standard");var second=clock.Check("p","standard");
            wait.Set();await first;await second;
            var updated=db.Version(db.Get("Codex").Version!);
            Assert(requests==1 && updated.Number==2 && updated.Factor==.8m && db.WalletOf("p").Balance==18,"R-04 single flight and forward-only rate");
            time.Step(1801);clock.Tick();await clock.Wait();
            Assert(requests==1,"R-03 dormant group");
            Activity("2");clock.Tick();await clock.Wait();
            Assert(requests==2 && db.Get("Codex").Version==updated.Id && db.WalletOf("p").Balance==16.4m,"R-04 expired group resumes, invalid ratio ignored");
        }
        using(var db=new Ledger(Make("periods"),time))
        {
            db.Create(new("p","P","USD"));
            db.Bind("p","sub2api","https://example.invalid",null);
            db.Configure("Codex",files,true,false,true);
            db.Model("m","待分组",q);db.Switch("Codex",db.Publish("p","group",1,["m"]).Id);
            db.Commit(db.Get("Codex"),"f",new(new(),[new("1","s","m",db.Now,new(10,2,0,1))],false,0),false,null);
            Reject(()=>db.Save(db.Settings with {Interval=0}),"R-01 reject zero");
            Reject(()=>db.Save(db.Settings with {Interval=6}),"R-01 reject six");
            for(int i=1;i<=5;i++)
            {
                db.Save(db.Settings with {Interval=i});int tries=0;
                await using var clock=new BalanceClock(db,time,(_,_)=>{tries++;return Task.FromException<Reading>(new TimeoutException());});
                await clock.Refresh("p");
                for(int n=0;n<2;n++){time.Step(15);clock.Tick();await clock.Wait();}
                Assert(tries==(i<=2?1:3),"R-01 active retry policy "+i);
            }
        }
    }
}
