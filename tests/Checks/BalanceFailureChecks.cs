using Deck;

static class BalanceFailureChecks
{
    public static async Task Run(string root,Action<bool,string> check)
    {
        await Expired(root,check);
        await SessionExpired(root,check);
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
            if(attempts is 2 or 6)return Task.FromException<Reading>(new HttpRequestException("secret URL",null,System.Net.HttpStatusCode.BadGateway));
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
        check(attempts==2 && notices.Count==1 && notices[0].Reason.Contains("502") && !notices[0].Reason.Contains("secret") &&
            db.BalanceWarnings().Single().Provider=="p","second consecutive failure immediately reports safe reason across minute boundaries");
        await Advance(60);
        check(attempts==3 && notices.Count==1 && db.BalanceWarnings().Single().Reason.Contains("超时"),"streak stays visible without repeating notifications");
        await scheduler.Refresh("p");
        check(db.BalanceWarnings().Length==0 && db.BalanceValue("p").Amount==79,"manual recovery clears counter and warning");
        await Advance(60);await Advance(60);
        check(notices.Count==2 && notices[0].LastSuccess!=notices[1].LastSuccess,"a new pair after success produces a distinct notification even across a hidden interval");
        var old=db.Remote("p")!;
        db.Unbind("p");
        check(db.BalanceWarnings().Length==0 && db.BalanceValue("p").Amount==79,"revocation clears retry warning and retains observation");
        check(db.RecordBalanceFailure(old,new TimeoutException(),false)==null,"old callback cannot create a stale warning");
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
        await timer.Refresh("a");
        await timer.Refresh("a");
        clock.Step(600);
        await timer.Wait();
        check(attempts==2 && db.BalanceWarnings() is [{NeedsLogin:true}] && db.Remote("a")?.NeedsLogin==true,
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
            await timer.Refresh("a");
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
