using Deck;
using static WalletCases;

static class ReceiptSignalChecks
{
    public static async Task Run(string root,Action<bool,string> check)
    {
        var time=new ManualClock();
        time.Set("2026-12-26T13:30:00+08:00");
        var (poll,input)=Case("R04");
        using(var db=new Ledger(Scenario.Folder(root,"signals-quiet"),time))
        {
            db.Create(new("a","A","USD"));db.Upgrade("a",100,0);
            int calls=0;
            await using var worker=new ReceiptCoordinator(db,time,(run,ct)=>{calls++;throw new Exception();});
            worker.Start();
            var b=db.Remote("a")!;
            for(int i=1;i<=poll.Number("polls");i++)
            {
                time.Step(poll.Number("intervalSeconds"));
                db.Observe(b,new(db.Now,100+poll.Money("balanceDeltaPerPoll")*i,poll.Money("debitDeltaPerPoll")*i,500000));
            }
            check(calls==input.Number("detailRuns") && time.Timers.Count==input.Number("browserWindows") &&
                db.NextReceipt()==null && db.RecentStatus("a")==null,"R04 60 balance reads, zero receipt tasks, no browser or idle timer");
        }
        var (masked,m)=Case("R05");
        foreach(var counter in new[]{false,true})
        {
            using var db=new Ledger(Scenario.Folder(root,"signals-counter-"+counter),time);
            db.Create(new("a","A","USD"));
            db.Upgrade("a",masked.Money("balanceBefore"),counter?masked.Money("usedBefore"):null);
            int runs=0;
            await using var worker=new ReceiptCoordinator(db,time,(run,ct)=>
            {
                runs++;
                if(db.BalanceValue("a").Amount!=78)throw new Exception("balance not committed before details");
                return Task.FromResult(new ReceiptBatch("42",[new("id",db.Now-31000,5,"测试",Paid:3,Unit:"CNY")],"complete"));
            });
            worker.Start();time.Step(6);
            var b=db.Remote("a")!;
            db.Observe(b,new(db.Now,masked.Money("balanceAfter"),counter?masked.Money("usedAfter"):null,500000));
            var candidate=db.PendingFunds("a",0).Sum(f=>f.Observation.Net??0);
            check(candidate==m.Money(counter?"candidate":"candidateWithoutCounter"),"R05 masked recharge needs comparable site counter "+counter);
            time.Step(30);await worker.Completion;
            check(runs==(counter?m.Number("detailRuns"):0) && db.WalletOf("a").Balance==0 &&
                db.Snapshot("a").Wallet.Credit==candidate && db.BalanceValue("a").Amount==78,"R05 verified batch changes only classified remote credit");
        }
        var (signals,expected)=Case("R06");
        var path=Scenario.Folder(root,"signals-merged");
        List<long> starts=[];
        var origin=time.GetUtcNow().ToUnixTimeMilliseconds()+5000;
        using(var db=new Ledger(path,time))
        {
            db.Create(new("a","A","USD"));db.Upgrade("a");
            var first=new TaskCompletionSource<ReceiptBatch>(TaskCreationOptions.RunContinuationsAsynchronously);
            var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var worker=new ReceiptCoordinator(db,time,(run,ct)=>
            {
                starts.Add((db.Now-origin)/1000);
                if(starts.Count==1){started.SetResult();return first.Task;}
                throw new HttpRequestException("private details");
            });
            worker.Start();
            var b=db.Remote("a")!;
            void At(long second)=>time.Step((origin+second*1000-db.Now)/1000d);
            var events=signals.GetProperty("signalSeconds").EnumerateArray().Select(i=>i.GetInt64()).ToArray();
            At(events[0]);db.Observe(b,new(db.Now,82,0,500000));
            At(events[1]);db.Observe(b,new(db.Now,85,0,500000));
            At(signals.Number("delaySeconds"));await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            At(events[2]);db.Observe(b,new(db.Now,88,0,500000));
            check(db.BalanceValue("a").Amount==88 && worker.Busy,"balance commit never waits for in-flight details");
            At(signals.Number("delaySeconds")+signals.Number("durationSeconds"));
            first.SetResult(new("42",[new("1",origin-500,2,"测试"),new("2",origin+11500,3,"测试")],"OK"));
            await worker.Completion;
            At(events[2]+signals.Number("delaySeconds"));await worker.Completion;
            check(starts.SequenceEqual(expected.GetProperty("runStartSeconds").EnumerateArray().Select(x=>x.GetInt64())) &&
                (long)db.One("SELECT count(*) FROM receipt_signal")! ==expected.Number("attemptedSignals") &&
                (long)db.One("SELECT count(*) FROM receipt_run WHERE state='review'")! ==expected.Number("pendingReviewRuns") &&
                db.Snapshot("a").Wallet.Credit==5 && db.PendingFunds("a",0).Length==1 &&
                db.Remote("a")!.Failures==0,"R06 queued signals coalesce, arrivals during processing get their own due time");
            At(signals.Number("restartSecond"));
        }
        using(var db=new Ledger(path,time))
        {
            int retries=0;
            await using var worker=new ReceiptCoordinator(db,time,(run,ct)=>{retries++;throw new Exception();});
            worker.Start();time.Step(60);
            db.Observe(db.Remote("a")!,new(db.Now,88,0,500000));time.Step(60);
            check(retries==expected.Number("automaticRetries") && db.RecentStatus("a")?.State=="review",
                "R06 failed details stay pending across restart without automatic retries");
            db.ReviewRecent("a");time.Step(.1);await worker.Completion;
            check(retries==1 && db.Remote("a")!.Last!.Balance==88,"manual recheck after a failed round does not replace valid balance");
        }
    }
}
