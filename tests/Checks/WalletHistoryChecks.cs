using Deck;
using static WalletCases;

static class WalletHistoryChecks
{
    public static void Run(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        var time=new ManualClock();
        time.Set("2026-12-26T23:00:00+08:00");
        using var db=new Ledger(Scenario.Folder(root,"wallet-history"),time);
        WalletPreview Preview(string id,string axis,long through,decimal target)
        {
            var state=db.Period(id);
            return db.PreviewSupplement(new(id,state.Id,state.Revision,axis,through,target));
        }
        WalletCommit Apply(WalletPreview p)=>db.ConfirmWallet(new(p.PreviewId,Ledger.Id()));
        var (local,l)=Case("W01");
        db.Create(new("a","A","USD"),local.Money("opening"));
        foreach(var change in local.GetProperty("changes").EnumerateArray())
            db.Correct("a",change.GetProperty("axis").GetString()=="credit"?"历史充值":"历史消费",
                change.Money("from"),change.Money("to"),change.GetProperty("linked").GetBoolean(),db.WalletOf("a").Balance,true,null);
        var w=db.Snapshot("a").Wallet;
        check(w.Balance==l.Money("balance") && w.PastCredit==l.Money("pastCredit") && w.PastSpent==l.Money("pastSpent") &&
            (db.Diary("a",0,default).Single().Expense.Amount??0)==l.Money("todaySpent"),"W01 local corrections preserve daily charges");
        var (credit,c)=Case("W02");
        db.Upgrade("a",credit.Money("balance"));
        var snapshot=db.Snapshot("a");
        check(snapshot.CreditPending==c.GetProperty("pendingHistoryAtStart").GetBoolean() && snapshot.SpendPending,"W02 skipped axes are independent");
        Apply(Preview("a","credit",snapshot.Cutoff,credit.Money("manualPast")));
        time.Step(3);
        var b=db.Remote("a")!;
        db.Observe(b,new(db.Now,100,0,500000));
        var receipt=db.Observations("a").Single(f=>f.Mark!=null).Observation;
        check(db.Snapshot("a").Wallet.Credit==credit.Money("afterT") && db.PendingFunds("a",0).Length==0 &&
            db.Snapshot("a").PaidByUnit["USD"]==receipt.Net,"unverified increase immediately books principal and default payment");
        db.Annotate(receipt.Id,new("充值",Paid:68,Unit:"CNY"),receipt.Net,receipt.Revision);
        time.Step(3);
        db.Observe(b,new(db.Now,80,20,500000));
        var delta=Preview("a","credit",db.Now,credit.Money("observedTotalCredit"));
        Apply(delta);
        var current=db.Snapshot("a");
        check(current.Wallet.TotalCredit==c.Money("totalCredit") && delta.Delta==c.Money("delta") && current.Balance==c.Money("balance") &&
            Preview("a","credit",db.Now,120).Delta==c.Money("repeatDelta") && current.PaidByUnit["CNY"]==68 &&
            !current.CreditPending && current.SpendPending && db.WalletOf("a")==w,"W02 verified post-T credit counts once, no local credit");
        reject(()=>db.Fund("bad","a",3,0,null,null),"cannot fund remote wallet");
        reject(()=>db.Correct("a","历史消费",25,0,false,5,true,null),"cannot edit frozen history");
        reject(()=>Preview("a","other",db.Now,0),"unknown supplement axis");
        reject(()=>Apply(Preview("a","credit",db.Now,100)),"lower history does not commit");
        var (spend,s)=Case("W03");
        db.Create(new("b","B","USD"));
        db.Upgrade("b",80,null,spend:spend.Money("past"));
        var t=db.Now;
        time.Step(100);
        db.Reconcile("b",t+1,t+40000,spend.Money("recorded"),true);
        var topup=Preview("b","spend",db.Now,spend.Money("target"));
        Apply(topup);
        var sheet=db.Supplements("b").Single();
        time.Step(120);
        db.Reconcile("b",t+120000,t+190000,spend.Money("newSpend"),true);
        var late=db.Reconcile("b",t+40000,t+70000,spend.Money("lateSpend"),true);
        var later=db.Reconciliations("b").First();
        reject(()=>db.ConfirmCoverage("b",sheet.Id,later.Id,1,db.Period("b").Revision),"unrelated later expense cannot cover supplement");
        db.ConfirmCoverage("b",sheet.Id,late.Id,spend.Money("confirmedOverlap"),db.Period("b").Revision);
        var corrected=db.Snapshot("b");
        check(topup.Delta==s.Money("delta") && corrected.Wallet.PastSpent==s.Money("pastShown") &&
            corrected.Wallet.TotalSpent==s.Money("totalSpent") && db.Supplements("b").Single().Remaining==s.Money("remaining") &&
            topup.BalanceDelta==s.Money("balanceChangeFromSupplement") && corrected.Balance==80,
            "W03 delayed bills retain actual date and consume confirmed overlap once");
        var (commands,e)=Case("W05");
        db.Create(new("c","C","USD"));
        db.Upgrade("c",80,null,spend:commands.Money("current"));
        var attempted=new Dictionary<string,ConfirmInput>();
        var outcomes=new List<string>();
        foreach(var row in commands.GetProperty("attempts").EnumerateArray())
        {
            var command=row.GetProperty("command").GetString()!;
            if(attempted.TryGetValue(command,out var prior))
            {
                db.ConfirmWallet(prior);outcomes.Add("replayed");continue;
            }
            var preview=Preview("c","spend",db.Now,row.Money("target"));
            outcomes.Add(preview.Outcome!);
            if(preview.Delta<=0)continue;
            attempted[command]=new(preview.PreviewId,command);
            db.ConfirmWallet(attempted[command]);
        }
        check(outcomes.SequenceEqual(e.GetProperty("outcomes").EnumerateArray().Select(r=>r.GetString())) &&
            db.Supplements("c").Length==e.Number("writes") && db.Snapshot("c").Wallet.TotalSpent==e.Money("end"),
            "W05 supplement command replay, aligned and below-target outcomes");
    }
}
