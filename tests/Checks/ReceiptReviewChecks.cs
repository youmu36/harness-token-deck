using Deck;
using static WalletCases;

static class ReceiptReviewChecks
{
    public static void Run(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        ClosedDay(root,check);
        PaymentCurrency(root,check,reject);
        var time=new ManualClock();time.Set("2026-12-26T14:00:00+08:00");
        using var db=new Ledger(Scenario.Folder(root,"receipt-reviews"),time);
        db.Create(new("v","V","USD"));
        var c=db.StageWallet(db.PrepareBinding("v","sub2api 账户","https://sub.vankit.top",null),new(db.Now,60,AccountId:8));
        db.ConfirmWallet(new(db.PreviewUpgrade(new("v",c.Revision,c.CandidateId,new("skip"),new("skip"))).PreviewId,"v-setup"));
        var at=db.Now;
        time.Step(802);
        db.Observe(db.Remote("v")!,new(db.Now,72,AccountId:8));
        var input=Case("R02");
        ReceiptRow[] activity=[new("activity",null,at+142000,10,null,null,"unmatched",true),
            new("activity",null,at+800000,2,null,null,"unmatched",true)];
        var pair=PageEvidence.Suggest([new("order","demo-a",at+100000,null,68,"CNY","order")],activity,480);
        ReceiptReview Stage()=>db.StageReceipts(db.ReceiptScope("v",null,false,null),"8",new(pair.Activity,true,null,1));
        var review=Stage();
        reject(()=>db.PreviewReceipts(review.Id,review.Revision),"unconfirmed gift and order are pending");
        var decision=new[]{new ReceiptDecision(0,"credit"),new ReceiptDecision(1,"gift")};
        var approved=db.ReviewReceipts(review.Id,review.Revision,decision,0);
        var preview=db.PreviewReceipts(review.Id,approved.Revision);
        check(preview is {Before:12,After:10,Delta:-2,Outcome:"applied"},"web review previews the net change from a default to a mixed credit");
        var committed=db.ConfirmWallet(new(preview.PreviewId,"receipts"));
        var w=db.Snapshot("v");
        check(w.Wallet.Credit==input.Expected.Money("credit") && w.Wallet.Gift==input.Expected.Money("gift") &&
            w.PaidByUnit["CNY"]==input.Expected.Money("paid") && w.Balance==72 && !db.PendingFunds("v",0).Any() &&
            db.ConfirmWallet(new(preview.PreviewId,"receipts"))==committed,"R02 review classifies principal and one gift with only one payment");
        review=Stage();
        approved=db.ReviewReceipts(review.Id,review.Revision,decision,0);
        preview=db.PreviewReceipts(review.Id,approved.Revision);
        db.ConfirmWallet(new(preview.PreviewId,"same-range"));
        check(preview.Delta==0 && db.Snapshot("v").Wallet==w.Wallet,"reimporting the identical page changes no amount");
        reject(()=>db.ReceiptRows(review.Id,0),"confirmation releases the reviewed rows immediately");
        var unknown=db.StageReceipts(db.ReceiptScope("v",null,false,"CNY"),"8",
            new([new("activity",null,at+1000,2,null,null,"unknown",true)],true,null,1));
        var excluded=db.ReviewReceipts(unknown.Id,unknown.Revision,[new(0,"excluded")],0);
        reject(()=>db.ReviewReceipts(unknown.Id,excluded.Revision,[new(0,"credit")],0),
            "excluded unknown evidence cannot be turned into a verified deposit");
        db.DiscardReceipts(unknown.Id);
        var stale=Stage();
        db.DiscardReceipts(stale.Id);
        reject(()=>db.ReceiptRows(stale.Id,0),"cancel releases staged review");
        db.Create(new("cross","跨日","USD"));
        time.Set("2026-12-27T23:58:00+08:00");
        db.Upgrade("cross");
        var actual=db.Now+90000;
        time.Step(150);
        db.Observe(db.Remote("cross")!,new(db.Now,90,0,500000));
        time.Step(31);
        var work=db.ClaimReceipt()!;
        while(work.Binding.Provider!="cross"){db.FinishReceipt(work,null);work=db.ClaimReceipt()!;}
        db.FinishReceipt(work,new("42",[new("new:100",actual,10,"订单")],"complete"));
        check(db.Snapshot("cross").Wallet.TotalCredit==10 &&
            db.DiaryMonth("cross","2026-12",true).Single(d=>d.Income==10).Day=="2026-12-27",
            "a verified deposit is booked at actual time, even across midnight");
        var duplicate=db.StageReceipts(db.ReceiptScope("cross",null,false,"CNY"),"42",
            new([new("log",null,actual,10,68,"CNY","credit")],true,null,1));
        reject(()=>db.PreviewReceipts(duplicate.Id,duplicate.Revision),"same amount from a different source needs manual review, not a second posting");
        db.DiscardReceipts(duplicate.Id);
        db.Create(new("n","N","USD"));
        var candidate=db.Stage("n");
        var scope=db.ReceiptScope("n",candidate.CandidateId,true,"CNY");
        var log=PageEvidence.Log(db.Now-5000,"充值",Case("R01").Input.GetProperty("details").GetString()!,"CNY");
        reject(()=>db.StageReceipts(scope,"999",new([log],true,null,1)),"wrong owner never opens preview");
        var partial=db.StageReceipts(scope,"42",new([log],false,"缺页",1));
        WalletPreview Setup(string set)=>db.PreviewUpgrade(new("n",candidate.Revision,candidate.CandidateId,new("auto",null,set),new("skip")));
        reject(()=>Setup(partial.Id),"partial history is a reference only");
        var set=db.StageReceipts(scope,"42",new([log,log],true,null,1));
        var upgrade=Setup(set.Id);
        db.ConfirmWallet(new(upgrade.PreviewId,"n-setup"));
        var snapshot=db.Snapshot("n");
        check(snapshot.Wallet.TotalCredit==24.691356m && snapshot.Wallet.Credit==0 && snapshot.SpendPending && snapshot.PaidUnit=="CNY" &&
            snapshot.Balance==80 && snapshot.PaidByUnit.Count==0,"complete log history goes only into baseline and preserves two identical credits");
    }

    static void PaymentCurrency(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        var clock=new ManualClock();clock.Set("2026-12-26T15:00:00+08:00");
        using var db=new Ledger(Scenario.Folder(root,"receipt-currency"),clock);
        db.Create(new("p","P","USD"));
        var c=db.Stage("p");
        var scope=db.ReceiptScope("p",c.CandidateId,true,null);
        var text=Case("R01").Input.GetProperty("details").GetString()!;
        var log=PageEvidence.Log(db.Now-10000,"充值",text,null);
        var list=Enumerable.Range(0,27).Select(i=>log with {At=log.At+i}).ToArray();
        list[0]=list[0] with {Paid=7,Unit="USD",CurrencyShown=true,Review=false,Issue=null};
        var draft=db.StageReceipts(scope,"42",new(list,true,null,2));
        check(draft.Pending==26 && draft.Paid.Count==1 && draft.Paid["USD"]==7,"payments with no currency are kept out of the totals");
        var local=db.ReviewReceipts(draft.Id,draft.Revision,[new(2,"credit",Unit:"USD")],0);
        reject(()=>db.ReviewCurrency(draft.Id,draft.Revision,"CNY",0),"old revision cannot replace a manual payment choice");
        var preview=db.ReviewCurrency(draft.Id,local.Revision,"CNY",1);
        check(preview is {Pending:0,PaidUnit:"CNY",Rows.Length:2} && preview.Paid["CNY"]==25*68 &&
            preview.Paid["USD"]==75 && preview.Credit==27*log.Amount,"payment default applies across pages without changing printed units or individual choices");
        var confirm=db.PreviewUpgrade(new("p",c.Revision,c.CandidateId,new("auto",null,draft.Id),new("skip")));
        reject(()=>db.ReviewCurrency(draft.Id,preview.Revision,"USD",0),"payment defaults cannot change after preview");
        db.ConfirmWallet(new(confirm.PreviewId,"payment"));
        check(db.Snapshot("p").PaidUnit=="CNY" && db.ReceiptScope("p",null,false,null).PaidUnit=="CNY",
            "confirmed wallet remembers the default selected after reading");
        check(db.ReceiptScope("p",null,false,"").PaidUnit==null,
            "a deliberate choice to confirm later overrides the remembered payment currency");
    }

    static void ClosedDay(string root,Action<bool,string> check)
    {
        var time=new ManualClock();time.Set("2026-12-24T12:00:00+08:00");
        using var db=new Ledger(Scenario.Folder(root,"verified-income"),time);
        db.Create(new("a","测试站","USD"));
        db.Upgrade("a");
        db.ConnectSync(Ledger.Id(),new("office"));
        var wallet=db.ConfirmLink(db.PreviewLink("a","A").PreviewId,"link").WalletId;
        time.Step(86400);
        var stamp=db.Now;
        time.Step(86400);
        db.Observe(db.Remote("a")!,new(db.Now,90,0,500000));
        var log=new ReceiptRow("log",null,stamp,10,68,"CNY","credit");
        var midnight=stamp-12*3600000L;
        void Collect(long? first,string command)
        {
            var scope=db.ReceiptScope("a",null,false,"CNY");
            var review=db.StageReceipts(scope,"42",new([log],true,null,2,first,first==null?null:db.Now));
            var view=db.PreviewReceipts(review.Id,review.Revision);
            db.ConfirmWallet(new(view.PreviewId,command));
        }
        DayMoney Export()=>db.ExportMonth(wallet,"2026-12").Days.Single(d=>d.Day=="2026-12-25" && d.Stream=="remoteDay").Money!;
        Collect(null,"screen");
        check(Export() is {Credit:10,IncomeComplete:false},"a user-selected page is not proof of all incoming funds for that day");
        Collect(midnight+1000,"partial");
        check(!Export().IncomeComplete,"a missing second prevents complete income coverage");
        Collect(midnight,"all");
        check(Export() is {Credit:10,IncomeComplete:true} && db.Snapshot("a").PaidByUnit["CNY"]==68,
            "verified full-date import upgrades existing evidence without repeating income or payment");
        var id=db.Observations("a").Single(r=>r.Observation.Kind=="远程到账").Observation.Id;
        db.Annotate(id,new("赠送"));
        check(Export() is {Credit:0,Gift:10,IncomeComplete:false},"a manual classification invalidates prior complete-income evidence");
        Collect(midnight,"reimport");
        check(Export() is {Credit:0,Gift:10,IncomeComplete:false},"re-reading a page cannot erase the user's newer classification");
    }
}
