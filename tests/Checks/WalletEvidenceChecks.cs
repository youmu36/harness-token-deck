using Deck;
using static WalletCases;

static class WalletEvidenceChecks
{
    public static void Run(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        var time=new ManualClock();
        time.Set("2026-12-26T13:00:00+08:00");
        using var db=new Ledger(Scenario.Folder(root,"counter-reset"),time);
        db.Create(new("a","计量","USD"));
        db.Upgrade("a",80,5);
        void Read(string provider,decimal balance,decimal? used)
        {
            time.Step(60);
            db.Observe(db.Remote(provider)!,new(db.Now,balance,used,500000));
        }
        Read("a",77,8);
        check(db.Snapshot("a").Actual==3,"initial comparable counter is usable");
        Read("a",77,2);
        Read("a",72,7);
        check(db.Snapshot("a") is {Actual:null,Difference:null,Wallet.TotalSpent:8},
            "counter rollback cannot fabricate continuity after exceeding the previous baseline");
        db.Create(new("b","核销","USD"));
        db.Upgrade("b",80,null);
        Read("b",82,null);
        var deposit=db.Observations("b").Single(f=>f.Mark!=null).Observation;
        db.Annotate(deposit.Id,new("退款"));
        check(db.Diary("b",0,default,true).Single().Refund==2 && db.Snapshot("b") is {Wallet.TotalCredit:0,PaidByUnit.Count:0} &&
            db.One("SELECT 1 FROM wallet_entry WHERE kind='movement' AND id=$0","remote:"+deposit.Id)==null,
            "a remote refund is shown once and is never a recharge");
        db.Create(new("c","区间","USD"));
        db.Upgrade("c",80,0);
        var start=db.Now;
        Read("c",76,4);
        Read("c",70,10);
        db.Reconcile("c",start+1,start+60001,4,true);
        check(db.Snapshot("c").Wallet.TotalSpent==10 && db.Diary("c",0,default,true).Single().Expense.Amount==10,
            "partial actual inside a continuous counter interval does not discard the remaining spend");
        time.Step(1);
        db.Reconcile("c",start+60001,start+120001,5,true);
        check(db.Snapshot("c").Wallet.TotalSpent==9,"whole reconciled period supersedes cumulative observations");
        db.Create(new("d","自动","USD"));
        var candidate=db.Stage("d",1,33.000001m);
        var preview=db.PreviewUpgrade(new("d",candidate.Revision,candidate.CandidateId,new("skip"),new("counter")));
        check(preview.Spend==33.000001m && preview.Credit==null,"explicit counter adoption uses the candidate's normalized value only");
        reject(()=>db.PreviewUpgrade(new("d",candidate.Revision,candidate.CandidateId,new("skip"),new("counter",999))),
            "cannot inject automatic history amount");
        db.ConfirmWallet(new(preview.PreviewId,Ledger.Id()));
        check(db.Snapshot("d") is {SpendPending:false,CreditPending:true,Wallet.PastSpent:33.000001m},
            "confirmed counter spending history does not decide recharge history");
        db.Create(new("e","迟到","USD"));
        db.Upgrade("e",80,null);
        start=db.Now;
        time.Step(120);
        var period=db.Period("e");
        var top=db.PreviewSupplement(new("e",period.Id,period.Revision,"spend",db.Now,7));
        db.ConfirmWallet(new(top.PreviewId,Ledger.Id()));
        var late=db.Reconcile("e",start+1,start+60000,5,true);
        db.Refund(late.Id,0,2);
        var note=db.Supplements("e").Single();
        check(db.CoverageEntries("e",note.Id,0,default).Single().Available==3,"coverage uses the net verified charge");
        reject(()=>db.ConfirmCoverage("e",note.Id,late.Id,4,db.Period("e").Revision),"cannot cover refunded expense");
        db.ConfirmCoverage("e",note.Id,late.Id,3,db.Period("e").Revision);
        reject(()=>db.Refund(late.Id,2,3),"refund cannot invalidate an already confirmed overlap");
    }
}
