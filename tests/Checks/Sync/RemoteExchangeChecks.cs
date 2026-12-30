using Deck;
using static WalletCases;

static partial class SyncChecks
{
    static async Task RemoteExchange(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        var time=new ManualClock();
        time.Set("2026-12-26T10:00:00+08:00");
        var space=Ledger.Id();
        var store=new MemorySyncStore();
        Ledger Demo(string name)
        {
            var db=new Ledger(Scenario.Folder(root,name),time);
            db.ConnectSync(space,new(name));
            db.Create(new("site",name,"USD"));
            return db;
        }
        using var a=Demo("main-source");
        using var b=Demo("second-source");
        using var c=Demo("replica");
        var first=new SyncCoordinator(a,store);
        var second=new SyncCoordinator(b,store);
        var copy=new SyncCoordinator(c,store);
        a.Upgrade("site",80,20,credit:100,spend:20);
        var link=a.ConfirmLink(a.PreviewLink("site","加速").PreviewId,"link");
        await first.RunAsync();
        check(!System.Text.Encoding.UTF8.GetString(store.Files.Single().Value).Contains("example.invalid"),
            "remote wallet is published without verified site or account by default");
        a.ChangeSync(a.Identity!.Settings with {MatchAccounts=true});
        await first.RunAsync();
        time.Step(60);
        b.Upgrade("site",80,20);
        b.Create(new("other","另一账户","USD"));
        b.Upgrade("other",80,20,"777");
        await second.RunAsync(pullOnly:true);
        check(b.CloudOptions("site").Single().Matched && b.CloudOptions("other").Length==0,
            "opt-in account hint recommends only a verified match, never auto-links");
        reject(()=>b.PreviewLink("other","不应合并",link.WalletId),"mismatched verified identities cannot force a link");
        b.ConfirmLink(b.PreviewLink("site","家用",link.WalletId).PreviewId,"link");
        await second.RunAsync();
        await first.RunAsync();
        await copy.RunAsync(pullOnly:true);
        var p=c.PreviewLink("site","只读",link.WalletId,true);
        check(p.Replica && p.PastCredit==100 && p.PastSpent==20,"replica adopts existing baseline and original cutoff");
        c.ConfirmLink(p.PreviewId,"replica-link");
        var state=c.Period("site");
        check(state.Replica && c.Remote("site")==null && c.DeviceView("site") is {Balance:80,TotalCredit:100,TotalSpent:20},
            "unauthorized local replica contributes no duplicate observation or opening");
        reject(()=>c.PreviewSupplement(new("site",state.Id,state.Revision,"credit",state.Start,99)),"replica cannot supplement");
        reject(()=>c.Reconcile("site",state.Start+1,c.Now,1,true),"replica cannot write charges");
        await copy.RunAsync();
        time.Step(60);
        a.Observe(a.Remote("site")!,new(a.Now,85,25,500000));
        var receipt=a.Observations("site").Single(f=>f.Mark!=null).Observation;
        a.Annotate(receipt.Id,new("充值",Paid:68,Unit:"CNY"));
        await first.RunAsync();await copy.RunAsync();
        check(c.DeviceView("site") is {Balance:85,Credit:10,Actual:5,TotalCredit:110,TotalSpent:25} &&
            c.DeviceView("site").Paid["CNY"]==68 && c.Snapshot("site").Balance==85,
            "replica displays latest peer balance without uploading it as its own observation");
        var snapshot=c.Snapshot("site");
        check(snapshot.PaidByUnit.GetValueOrDefault("CNY")==68 && snapshot.Actual==5 && snapshot.Difference==null &&
            !snapshot.CreditPending && !snapshot.SpendPending,"a read-only wallet shows the same paid units and partial charge as its device view");
        check(c.DiaryMonth("site","2026-12",true).Single() is {Income:10,Expense.Amount:5} &&
            c.Wallets().Accounts.Single().ThisMonth.Amount==5,"remote replica wallet and diary show the selected account-day once");
        check(c.LastHead(c.Identity!,c.Identity!.Device,c.Identity.Lineage)==null && !c.HasSyncPending,
            "replica never re-exports a downloaded balance or identity or queues an empty manifest");
        await second.RunAsync();
        var shared=b.Snapshot("site");
        Console.WriteLine($"Authorized B balance {shared.Balance}, credit {shared.Wallet.TotalCredit}, charged {shared.Actual}, merged {b.DeviceView("site").Balance}");
        check(shared is {Balance:85,Actual:5,Wallet.TotalCredit:110,Wallet.TotalSpent:25} &&
            shared.PaidByUnit.GetValueOrDefault("CNY")==68 && b.BalanceValue("site").Amount==85 &&
            b.Remote("site")!.Last!.Balance==80 && b.Wallets().Accounts.Single(x=>x.Provider.Id=="site").Today.Amount==5 &&
            b.DiaryMonth("site","2026-12",true).Single() is {Income:10,Expense.Amount:5},
            "authorized wallet uses the shared account day and newest balance without changing polling evidence");
        var reads=b.RemoteProjectionReads;
        for(int i=0;i<20;i++)_ = b.BalanceValue("site");
        check(reads==b.RemoteProjectionReads && b.StatementPage("site","2026-12-26",true,0).SharedDay is {Income:10,Expense.Amount:5},
            "warm balance bar reuses the merged wallet, statement shows shared totals separately from local evidence");
        void TopUp(Ledger db,decimal target)
        {
            var period=db.Period("site");
            var view=db.PreviewSupplement(new("site",period.Id,period.Revision,"credit",db.Snapshot("site").Cutoff,target));
            check(view.Before==100 && view.Delta==25,"each authorized writer sees the same shared supplement basis");
            db.ConfirmWallet(new(view.PreviewId,Ledger.Id()));
        }
        void Usage(Ledger db,string name,long input)
        {
            db.Configure("Codex",Scenario.Folder(root,name),true,false,true);
            db.Model("m","待分组",Scenario.Standard);
            db.Switch("Codex",db.Publish("site","A",1,["m"]).Id);
            time.Step(1);
            db.Live("Codex",new(name,name,"m",db.Now,new(input,0,0,0)));
        }
        Usage(a,"shared-office",6000000);Usage(b,"shared-home",4000000);
        TopUp(a,125);TopUp(b,125);
        await second.RunAsync();await first.RunAsync();await second.RunAsync();
        check(a.DeviceView("site").TotalCredit==135 && b.DeviceView("site").TotalCredit==135 &&
            a.SyncConflicts().Length==0,"two real nodes setting the same remote history keep one amount despite different local openings");
        time.Step(60);
        b.Observe(b.Remote("site")!,new(b.Now,75,25,500000));
        await second.RunAsync();await first.RunAsync();await copy.RunAsync(pullOnly:true);
        check(new[]{a,b,c}.All(db=>db.Snapshot("site") is {Balance:75,Wallet.TotalCredit:135,Estimate:20,Difference:null}) &&
            a.Remote("site")!.Last!.Balance==85 && c.Remote("site")==null,
            "a newer reading converges on both writers and the replica without forwarding it");
        var device=b.Identity!;
        a.ExcludeUsage(device.Device,device.Lineage,"Codex","2026-12-26","2026-12-26",true);
        check(a.Snapshot("site") is {Estimate:12,Balance:75,Wallet.TotalCredit:135},"source exclusion affects estimates only");
        a.ExcludeUsage(device.Device,device.Lineage,"Codex","2026-12-26","2026-12-26",false);
        check(a.Snapshot("site").Estimate==20,"restoring the source invalidates the wallet cache");
        var priorLink=c.SyncLinks().Single();
        c.DisableSync("site",priorLink.WalletId);
        check(c.Snapshot("site") is {Balance:75,Wallet.TotalCredit:135} &&
            c.CloudOptions("").Any(option=>option.WalletId==priorLink.WalletId),"stopped replica keeps last complete snapshot and can be restored again");
        b.ChangeState("site",null,"archived");
        check(b.SyncLinks().Length==0,"archiving suspends the cloud scope in the same transaction");
    }
}
