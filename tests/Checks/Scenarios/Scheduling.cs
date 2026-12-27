using Deck;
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
            signal.Reset(); time.Step(18); var due = clock.State; time.Step(2);
            var duplicate = clock.Request(); signal.Set(); await clock.Completion;
            Assert(due.Busy && reads == 3 && due == duplicate, "single flight at automatic deadline");
        }
    }

    async Task RemoteBalances()
    {
        time.Set("2026-12-16T12:00:00+08:00");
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
            Assert(tries==3 && Account().Available is {Amount:126,Source:"远程 · 已过期"},"R-01 two retries then stale last reading");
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

    async Task RemoteFactors()
    {
        time.Set("2026-12-16T14:00:00+08:00");
        var files=Make("factor-source");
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
            void Activity(string key)=>db.Live("Codex",new(key,"s","m",db.Now,new(1000000,0,0,0)),"x");
            Activity("1");time.Step(1);
            var first=clock.Check("p","standard");var second=clock.Check("p","standard");
            var busy=clock.Busy;
            wait.Set();await first;await second;
            Assert(busy && SpinWait.SpinUntil(()=>!clock.Busy,1000),"factor clock busy only while a request is active");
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
            db.Live("Codex",new("1","s","m",db.Now,new(10,2,0,1)),"f");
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
