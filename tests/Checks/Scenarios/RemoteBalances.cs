using Deck;
using Deck.Sources;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using ZstdSharp;
using static System.IO.Path;

sealed partial class CheckSuite
{
    async Task RemoteBalances()
    {
        using(var db=new Ledger(Make("remote"),time))
        {
            db.Create(new("p","Provider","USD"),20);
            var b=db.Bind("p","New API","https://example.invalid","42");
            using var http=new HttpClient(new FakeSite(Fixture));
            var api=new RemoteClient(http,_=>"sample");
            Assert(await api.Query(b,default)==new Reading(0,1.97531m,1.02469m,500000),"New API separate public unit, quota and cumulative");
            Assert((await api.Query(b with {Kind="sub2api",User=null},default)).Balance==1.2345678901239m,"sub2api balance, never remaining");
            Assert((await api.Query(b with {Kind="DeepSeek",Address="https://api.deepseek.com",User=null},default)).Balance==3.89m,"DeepSeek currency matched");
            db.Observe(b,new(db.Now,20,10));time.Step(60);
            db.Observe(b,new(db.Now,75,10));
            var inc=db.Observations("p").First().Observation;
            Account Account()=>db.Wallets().Accounts.Single();
            Assert(inc.Net==55 && Account().Available is {Amount:75,Pending:0} && Account().Paid["USD"]==55 && Account().Credit==55,"W-03 default recharge, balance immediately available");
            db.Annotate(inc.Id,new("混合",50));
            Assert(Account().Credit==50 && Account().Paid["USD"]==50 && Account().Available.Amount==75,"W-03 mixed credit, gift and default payment");
            db.Annotate(inc.Id,new("赠送"));
            Assert(Account().Credit==0 && Account().Paid.Count==0 && Account().Wallet.Balance==75 && Account().Wallet.Gift==55 && Account().Available.Amount==75,"W-03 revise gift without adding balance");
            db.Fund("manual","p",55,0,68,"CNY");
            db.Annotate(inc.Id,new("关联",Link:"manual"));
            db.Fund("manual","p",55,0,60,"CNY");
            Assert(Account().Credit==55 && Account().Paid["CNY"]==60 && Account().Available.Amount==75 && Account().Wallet.Balance==75,"W-04 linked payment counted once");
            var next=db.Bind("p","New API","https://example.invalid","42");
            time.Step(1);db.Observe(b,new(db.Now,300));
            Assert(Account().Available.Remote!.Last==null && Account().Available.Source=="本地估算","W-01 ignore delayed previous binding");
            db.Observe(next,new(db.Now,20,10));time.Step(1);
            db.Observe(next,new(db.Now,73,12));db.Observe(next,new(db.Now,73,12));
            Assert(db.Observations("p").Count(x=>x.Observation.Binding==next.Id)==2 && db.Observations("p").First().Observation is {Net:55,Debit:2},"R-05 monotone cumulative and repeat");
            time.Step(1);db.Observe(next,new(db.Now,126,3));
            Assert(db.Observations("p").First().Observation is {Net:null,Debit:null} && Account().Credit==110,"R-05 counter reset starts a fresh baseline");
            int tries=0;
            await using var remoteClock=new BalanceClock(db,time,(_,_)=>++tries<4?Task.FromException<Reading>(new TimeoutException()):Task.FromResult(new Reading(0,84)));
            await remoteClock.Refresh("p");
            time.Step(14);remoteClock.Tick();await remoteClock.Wait();
            Assert(tries==1 && Account().Available.Amount==126,"R-02 retry retains remote");
            time.Step(1);remoteClock.Tick();await remoteClock.Wait();time.Step(15);remoteClock.Tick();await remoteClock.Wait();
            Assert(tries==3 && Account().Available is {Amount:130,Source:"本地回退"},"R-01 two retries then fallback");
            time.Step(270);remoteClock.Tick();await remoteClock.Wait();
            Assert(tries==4 && Account().Available.Amount==84,"R-02 recovery on original cycle");
            var range=db.Reconcile("p",db.Now-10000,db.Now,12,true);
            db.Reconcile("p",range.From,range.Until,12,true);
            Assert(db.Reconciliations("p").Length==1,"interval idempotence");
            Reject(()=>db.Reconcile("p",range.From-1,range.Until,1,true),"overlapping debit");
            var backup=Combine(dir,"accounts.deck");
            db.Backup(backup); Ledger.Restore(backup,Combine(dir,"accounts-copy"));
            using var copy=new Ledger(Combine(dir,"accounts-copy"));
            Assert(copy.Bindings().Length==0 && copy.Observations("p").Length==db.Observations("p").Length,"D-03 preserve evidence, require rebind");
        }
    }
}
