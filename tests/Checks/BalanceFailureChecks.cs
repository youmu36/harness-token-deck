using Deck;

static class BalanceFailureChecks
{
    public static async Task Run(string root,Action<bool,string> check)
    {
        await Expired(root,check);
        await SessionExpired(root,check);
        await MixedFailures(root,check);
        var clock=new ManualClock();
        clock.Set("2026-12-26T14:00:00+08:00");
        using var db=new Ledger(Scenario.Folder(root,"sync-failure"),clock);
        db.Create(new("p","第一站","USD"));
        db.Save(db.Settings with {Interval=1});
        db.Configure("Codex",Scenario.Folder(root,"failure-source"),true,false,true);
        db.Model("m","待分组",Scenario.Standard);
        db.Switch("Codex",db.Publish("p","g",1,["m"]).Id);
        db.Upgrade("p");
        clock.Step(1);
        db.Live("Codex",new("1","s","m",db.Now,new(1,0,0,0)));
        var notices=new List<BalanceWarning>();
        int attempts=0;
        Task<Reading> Query(Binding _,CancellationToken token)
        {
            attempts++;
            if(attempts==4)return Task.FromResult(new Reading(0,79,1,500000));
            if(attempts is 3 or 6)return Task.FromException<Reading>(new HttpRequestException("secret URL",null,System.Net.HttpStatusCode.BadGateway));
            return Task.FromException<Reading>(new TimeoutException("secret URL"));
        }
        await using var scheduler=new BalanceClock(db,clock,Query);
        scheduler.Warning+=notices.Add;
        scheduler.Start();
        async Task Advance(int seconds){clock.Step(seconds);await scheduler.Wait();}
        await Advance(3);
        check(attempts==1 && notices.Count==0 && db.BalanceValue("p").Amount==80,"one failure keeps verified balance, no premature warning");
        await Advance(59);
        check(attempts==1,"one-minute schedule has no short retries");
        await Advance(1);
        check(attempts==2 && notices.Count==0 && db.Remote("p")!.Failures==1,"startup is not a scheduled failure");
        await scheduler.Refresh("p");
        check(attempts==2,"manual click inside cooldown is free");
        await Advance(60);
        check(attempts==3 && notices.Count==1 && notices[0].Reason.Contains("502") && !notices[0].Reason.Contains("secret") &&
            db.BalanceWarnings().Single().Provider=="p","second consecutive failure immediately reports safe reason across minute boundaries");
        await Advance(60);
        check(attempts==4 && notices.Count==1,"recovery does not repeat warning");
        await scheduler.Refresh("p");
        check(db.BalanceWarnings().Length==0 && db.BalanceValue("p").Amount==79,"manual recovery clears counter and warning");
        await Advance(60);await Advance(60);
        check(notices.Count==2 && notices[0].LastSuccess!=notices[1].LastSuccess,"a new pair after success produces a distinct notification even across a hidden interval");
        var old=db.Remote("p")!;
        db.Unbind("p");
        check(db.BalanceWarnings().Length==0 && db.BalanceValue("p").Amount==79,"revocation clears retry warning and retains observation");
        check(db.RecordBalanceFailure(old,new TimeoutException(),false)==null,"old callback cannot create a stale warning");
    }

    static async Task MixedFailures(string root,Action<bool,string> check)
    {
        var clock=new ManualClock();
        clock.Set("2026-12-26T15:30:00+08:00");
        using var db=new Ledger(Scenario.Folder(root,"mixed-failures"),clock);
        db.Create(new("mix","间歇故障","USD"));
        db.Upgrade("mix");
        var original=db.Remote("mix")!;
        int attempts=0;
        var notices=new List<BalanceWarning>();
        await using var timer=new BalanceClock(db,clock,(_,_)=>++attempts switch
        {
            1=>Task.FromException<Reading>(new TimeoutException()),
            3=>Task.FromException<Reading>(new HttpRequestException("private",null,System.Net.HttpStatusCode.Forbidden)),
            5=>Task.FromException<Reading>(new InvalidDataException(RemoteClient.VerificationRequired)),
            7 or 10=>Task.FromResult(new Reading(0,79,1,500000)),
            _=>Task.FromException<Reading>(new InvalidDataException(RemoteClient.NewLoginRequired))
        });
        timer.Warning+=notices.Add;
        timer.Start();
        async Task Advance(int seconds){clock.Step(seconds);await timer.Wait();}
        await Advance(3);
        check(db.Remote("mix")!.Failures==0,"startup is independent");
        await Advance(300);
        check(db.Remote("mix") is {NeedsLogin:true,Failures:1},"explicit rejection requires interaction");
        await Advance(300);
        await timer.Refresh("mix");
        check(db.Remote("mix") is {NeedsLogin:false,LoginFailures:0} && db.BalanceWarnings().Single().Reason.Contains("403"),
            "forbidden is not proof of a revoked login");
        for(int i=4;i<=7;i++){
            await Advance(300);
            await timer.Refresh("mix");
            if(i==5)check(db.BalanceWarnings().Single().Reason.Contains("网页验证"),"explicit verification");
        }
        check(attempts==7 && db.Remote("mix") is {Failures:0,LoginFailures:0,Last.Balance:79} &&
            db.Remote("mix")!.Id==original.Id && db.BalanceWarnings().Length==0,"manual recovery keeps grant");
        await Advance(300);await Advance(600);
        await timer.Refresh("mix",manual:false);
        check(attempts==8 && db.BalanceWarnings() is [{NeedsLogin:true,CanRetry:true}],"explicit expiry pauses polling");
        await timer.Refresh("mix");
        await Advance(60);
        await timer.Refresh("mix");
        check(attempts==10 && db.Remote("mix") is {NeedsLogin:false,LoginFailures:0} && db.BalanceWarnings().Length==0,
            "manual retry resumes a paused binding using the original grant");
        await Backoff(root,check);
    }

    static async Task Backoff(string root,Action<bool,string> check)
    {
        var clock=new ManualClock();
        clock.Set("2026-12-26T17:00:00+08:00");
        using var db=new Ledger(Scenario.Folder(root,"backoff"),clock);
        db.Create(new("p","站点","USD"));db.Upgrade("p");
        int calls=0,alerts=0;
        await using var timer=new BalanceClock(db,clock,(_,_)=>Task.FromException<Reading>(
            ++calls==3?new RateLimitException(TimeSpan.FromSeconds(660)):new TimeoutException()));
        timer.Warning+=_=>alerts++;
        async Task Step(int n){clock.Step(n);timer.Tick();await timer.Wait();}
        await Step(0);await Step(60);
        check(calls==2 && db.Remote("p")!.Failures==1 && alerts==0,"one extra retry counts zero");
        await Step(240);await Step(300);await Step(300);await timer.Refresh("p");
        check(calls==3 && alerts==1 && db.Remote("p")!.Failures==2,"Retry-After blocks manual and scheduled queries");
        await Step(300);
        check(calls==4 && alerts==1,"no catch-up storm");
    }

    static async Task SessionExpired(string root,Action<bool,string> check)
    {
        var clock=new ManualClock();clock.Set("2026-12-26T15:00:00+08:00");
        using var db=new Ledger(Scenario.Folder(root,"expired-session"),clock);
        db.Create(new("a","测试站","USD"));
        db.Upgrade("a");
        int attempts=0;
        await using var timer=new BalanceClock(db,clock,(_,_)=>{
            attempts++;
            return Task.FromException<Reading>(new InvalidDataException(RemoteClient.NewLoginRequired));
        });
        timer.Start();
        clock.Step(3);await timer.Wait();
        await timer.Refresh("a");
        await timer.Refresh("a");
        clock.Step(600);
        await timer.Wait();
        check(attempts==1 && db.BalanceWarnings() is [{NeedsLogin:true}] && db.Remote("a")?.NeedsLogin==true,
            "confirmed expired browser login stops automatic requests while retaining same-site login preferences");
    }

    static async Task Expired(string root,Action<bool,string> check)
    {
        var clock=new ManualClock();clock.Set("2026-12-26T15:00:00+08:00");
        var path=Scenario.Folder(root,"expired-login");
        string period;
        using(var db=new Ledger(path,clock))
        {
            db.Create(new("a","测试站","USD"));
            var account=db.PrepareBinding("a","New API","https://long.moyuu.cc","42");
            var c=db.StageWallet(account,new(db.Now,50,0,500000));
            var preview=db.PreviewUpgrade(new("a",c.Revision,c.CandidateId,new("skip"),new("skip")));
            period=db.ConfirmWallet(new(preview.PreviewId,"initial")).PeriodId;
            var notices=new List<BalanceWarning>();
            await using var timer=new BalanceClock(db,clock,(_,_)=>Task.FromException<Reading>(
                new HttpRequestException("secret URL",null,System.Net.HttpStatusCode.Unauthorized)));
            timer.Warning+=notices.Add;
            timer.Start();
            clock.Step(3);await timer.Wait();
            check(db.Remote("a")==null && notices is [{Name:"测试站",NeedsLogin:true}] &&
                db.BalanceWarnings().SequenceEqual(notices) && !notices[0].Reason.Contains("secret"),
                "invalid authorization removes the grant and persists its safe warning in one transaction");
        }
        using var again=new Ledger(path,clock);
        check(again.BalanceWarnings() is [{Provider:"a",NeedsLogin:true}] && again.BalanceValue("a").Amount==50,
            "reopening the window or ledger still offers re-login with the previous reading");
        clock.Step(20);
        var site=again.Wallets().Accounts.Single().Available.PreviousSite!;
        check(site.Address=="https://long.moyuu.cc","re-login retains the exact authorized origin, independent from the canonical account identity");
        var same=again.StageWallet(again.PrepareBinding("a",site.Kind,site.Address,"42"),new(again.Now,49,1,500000));
        var renewal=again.PreviewUpgrade(new("a",same.Revision,same.CandidateId,new("skip"),new("skip")));
        check(again.ConfirmWallet(new(renewal.PreviewId,"renewal")).PeriodId==period && again.BalanceWarnings().Length==0,
            "verified re-login clears the authorization warning and preserves the accounting period");
        var old=again.Remote("a")!;
        clock.Step(2);
        again.Observe(old,new(clock.GetUtcNow().ToUnixTimeMilliseconds(),48,2,500000));
        again.RevokeIfCurrent(old);
        check(again.Remote("a")?.Last?.Balance==48 && again.BalanceWarnings().Length==0,
            "a late unauthorized response cannot revoke a more recent successful observation");
    }
}
