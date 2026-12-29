using Deck;
using static WalletCases;

static class PaymentChecks
{
    public static void Run(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        var clock=new ManualClock();
        clock.Set("2026-12-20T12:00:00+08:00");
        var path=Scenario.Folder(root,"payment-rate");
        using(var db=new Ledger(path,clock))
        {
            db.Create(new("p","P","USD"));
            db.Upgrade("p",10,null);
            clock.Step(5);
            db.Observe(db.Remote("p")!,new(db.Now,10.012345m,null,500000));
            var before=db.Snapshot("p");
            check(before.PaidByUnit["USD"]==.012345m && before.Wallet.Credit==.012345m &&
                db.PendingFunds("p",0).Length==0,"balance only, no integer threshold, rounding or review queue");
            void Rate(decimal rate)=>db.SetPaymentRate("p",before.PeriodId,before.Revision,rate,"CNY");
            reject(()=>Rate(0),"zero payment multiplier");
            Rate(6.812345m);
            reject(()=>Rate(7),"stale payment settings");
            clock.Step(31);
            db.FinishReceipt(db.ClaimReceipt()!,null);
        }
        using var book=new Ledger(path,clock);
        var b=book.Remote("p")!;
        clock.Step(100);
        book.Observe(b,new(book.Now,20.012345m,null,500000));
        var at=book.Now-1000;
        var account=book.Snapshot("p");
        check(account.PaidByUnit["CNY"]==68.12345m && account.PaidByUnit["USD"]==.012345m &&
            account.PaymentRate==6.812345m,"rate survives restart and leaves the earlier credit unchanged");
        clock.Step(31);
        var run=book.ClaimReceipt()!;
        book.SetPaymentRate("p",account.PeriodId,account.Revision,2,"USD");
        reject(()=>book.FinishReceipt(run,new("999",[new("other",at,10,"bad")],"")),"wrong account cannot replace a default");
        book.FinishReceipt(run,new("42",[new("order",at,10,"test",Bonus:2)],""));
        var replaced=book.Snapshot("p");
        check(replaced is {Wallet.Credit:8.012345m,Wallet.Gift:2} && replaced.PaidByUnit["CNY"]==54.498760m &&
            book.Receipts("p",0).Length==2,"replacement uses the original rate on principal even after settings change");
        clock.Step(10);
        book.Observe(b,new(book.Now,23.012345m,null,500000));
        var edit=book.Observations("p").First(r=>r.Mark!=null).Observation;
        book.Annotate(edit.Id,new("赠送"),expected:edit.Revision);
        clock.Step(31);
        book.FinishReceipt(book.ClaimReceipt()!,new("42",[new("later",edit.At-1000,3,"test",Paid:1,Unit:"CNY")],""));
        check(book.Snapshot("p") is {Wallet.Credit:8.012345m,Wallet.Gift:5,Balance:23.012345m} &&
            book.Snapshot("p").PaidByUnit["CNY"]==54.498760m,"manual gift beats delayed order and removes provisional payment");
        check(book.One("SELECT 1 FROM wallet_entry e LEFT JOIN movements m USING(id) WHERE e.kind='movement' AND m.id IS NULL")==null,
            "replacement leaves no orphaned movement index");
    }
}
