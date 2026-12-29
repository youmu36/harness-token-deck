using Deck;
using static WalletCases;

static partial class SyncChecks
{
    static async Task ExistingRemoteWallets(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        await SkippedHistory(root,check);
        var clock=new ManualClock();
        clock.Set("2026-12-21T10:00:00+08:00");
        var space=Ledger.Id();
        var store=new MemorySyncStore();
        Ledger Open(string name)
        {
            var db=new Ledger(Scenario.Folder(root,"existing-remote-"+name),clock);
            db.ConnectSync(space,new(name));
            db.Create(new("p",name,"USD"));
            return db;
        }
        void Observe(Ledger db,decimal balance,decimal used)=>db.Observe(db.Remote("p")!,new(db.Now,balance,used,500000));
        using var a=Open("A");
        using var b=Open("B");
        var aa=new SyncCoordinator(a,store);
        var bb=new SyncCoordinator(b,store);
        a.Upgrade("p",80,20);
        var link=a.ConfirmLink(a.PreviewLink("p","A").PreviewId,"start");
        clock.Step(60);
        Observe(a,85,25);
        await aa.RunAsync();
        clock.Step(86400);
        b.Upgrade("p",85,25,credit:110,spend:25);
        clock.Step(60);
        Observe(b,82,28);
        await bb.RunAsync(pullOnly:true);
        var preview=b.PreviewLink("p","B",link.WalletId);
        check(preview.CreditPending && preview.SpendPending,"index-only preview never promises an unadjusted lifetime total");
        await new SyncCoordinator(b,store,restore:link.WalletId).RunAsync(pullOnly:true);
        b.ConfirmLink(preview.PreviewId,"join");
        await bb.RunAsync();await aa.RunAsync();
        void Both(Func<WalletSnapshot,bool> valid,string label)=>check(new[]{a,b}.All(db=>valid(db.Snapshot("p"))),label);
        Both(s=>s is {CreditPending:false,SpendPending:false,Conflicts:0,Balance:82,
            Wallet.PastCredit:100,Wallet.PastSpent:20,Wallet.TotalCredit:110,Wallet.TotalSpent:28},
            "later wallet fills skipped cloud history minus day evidence, with spending on both sides");
        check(a.Remote("p")!.Last!.Balance==85 && b.Remote("p")!.Last!.Balance==82,
            "joined balances do not mutate either site's polling baseline");
        clock.Step(1);
        Observe(b,82,28); // First stable sample closes the preceding spending interval.
        await bb.RunAsync();
        _=b.Snapshot("p");
        var reads=b.RemoteProjectionReads;
        var fresh=true;
        for(int i=0;i<12;i++)
        {
            clock.Step(2);Observe(b,82,28);
            fresh&=b.Snapshot("p").ObservedAt==b.Now;
        }
        check(fresh && b.RemoteProjectionReads==reads && !b.HasSyncPending,"quiet polls do not rebuild or republish history");
        clock.Step(86400);
        Observe(a,92,28);
        Observe(b,92,28);
        var order=b.Observations("p").First(f=>f.Mark!=null).Observation;
        b.Annotate(order.Id,new("混合",8,54,"CNY"),expected:order.Revision);
        await aa.RunAsync();await bb.RunAsync();await aa.RunAsync();
        Both(s=>s is {Wallet.TotalCredit:118,Wallet.Gift:2,Conflicts:0} && s.PaidByUnit["CNY"]==54 &&
            s.PaidByUnit["USD"]==10,"manual payment outranks the same inferred amount without duplicating it");
        var state=a.ExportWallet(link);
        var part=a.ExportMonth(link.WalletId,"2026-12");
        var data=part.Days.Last(d=>d.Money?.DefaultCredit>0);
        var id=a.Identity!;
        var header=new SyncManifest(4,space,id.Device,id.Lineage,1,Ledger.Id(),null,a.Now,"A",[],[state]);
        var file=new PartRef("test",1,data.Revision,link.WalletId,part.Month);
        reject(()=>SyncValidation.Part(part with {Schema=3,Days=[data]},header,file),"legacy segments cannot claim default payment evidence");
        reject(()=>SyncValidation.Part(part with {Days=[data with {Money=data.Money! with {DefaultCredit=11}}]},header,file),
            "a default payment cannot cover more than its principal");
        var writes=store.Writes;
        await bb.RunAsync();await aa.RunAsync();
        check(store.Writes==writes,"opening repair and repeated downloads converge to idle");
        var shared=b.Snapshot("p");
        var scope=b.ReceiptScope("p",null,true,"USD");
        check(scope.Cutoff==link.Cutoff && shared.Cutoff==scope.Cutoff && scope.Cutoff<b.Period("p").Start,
            "web history and supplement use the common opening rather than the later local login");
        var topup=b.PreviewSupplement(new("p",shared.PeriodId,shared.Revision,"credit",shared.Cutoff,105));
        check(topup is {Before:100,Delta:5},"a later writer compares against shared history excluding current receipts");
        b.ConfirmWallet(new(topup.PreviewId,"supplement"));
        await bb.RunAsync();await aa.RunAsync();
        Both(s=>s is {Wallet.PastCredit:105,Wallet.TotalCredit:123},"supplement advances common history by the difference once");
        using var c=Open("C");
        var cc=new SyncCoordinator(c,store);
        await cc.RunAsync(pullOnly:true);
        var restore=c.PreviewLink("p","C",link.WalletId,true);
        clock.Step(60);
        Observe(b,91,29);
        await bb.RunAsync();
        await new SyncCoordinator(c,store,restore:link.WalletId).RunAsync(pullOnly:true);
        c.ConfirmLink(restore.PreviewId,"restore");
        check(c.Snapshot("p") is {Balance:91,Conflicts:0,Wallet.PastCredit:105} && c.Remote("p")==null,
            "a balance update during restore keeps the preview valid and uses the refreshed sample");
        var older=a.Snapshot("p");
        var stale=a.PreviewSupplement(new("p",older.PeriodId,older.Revision,"credit",older.Cutoff,110));
        shared=b.Snapshot("p");
        var newer=b.PreviewSupplement(new("p",shared.PeriodId,shared.Revision,"credit",shared.Cutoff,106));
        b.ConfirmWallet(new(newer.PreviewId,"advance"));
        await bb.RunAsync();await aa.RunAsync();
        reject(()=>a.ConfirmWallet(new(stale.PreviewId,"stale")),"changed history still invalidates a supplement preview");
        var confirmed=a.Observations("p").First(f=>f.Mark!=null).Observation;
        a.Annotate(confirmed.Id,new("充值",Paid:1,Unit:"CNY"));
        await aa.RunAsync();await bb.RunAsync();
        Both(s=>s is {CreditConflict:true,Wallet.PastCredit:106,Wallet.PastSpent:20},
            "a real day dispute never blanks either shared history axis");
    }

    static async Task SkippedHistory(string root,Action<bool,string> check)
    {
        var clock=new ManualClock();
        clock.Set("2026-12-25T10:00:00+08:00");
        var storage=new MemorySyncStore();
        var space=Ledger.Id();
        using var a=new Ledger(Scenario.Folder(root,"skipped-A"),clock);
        using var b=new Ledger(Scenario.Folder(root,"skipped-B"),clock);
        foreach(var db in new[]{a,b})
        {
            db.Create(new("p","site","USD"));
            db.ConnectSync(space,new(db==a?"A":"B"));
        }
        a.Upgrade("p",80,20);
        var link=a.ConfirmLink(a.PreviewLink("p","A").PreviewId,"link");
        var source=new SyncCoordinator(a,storage);
        var join=new SyncCoordinator(b,storage);
        clock.Step(60);
        b.Upgrade("p",80,20,credit:100,spend:20);
        clock.Step(60);
        a.Observe(a.Remote("p")!,new(a.Now,85,20,500000));
        await source.RunAsync();
        await join.RunAsync(pullOnly:true);
        var preview=b.PreviewLink("p","B",link.WalletId);
        // Simulate a pre-upgrade link with the local values saved as its change base
        // before the remote segments were available.
        var second=b.ConfirmLink(preview.PreviewId,"join");
        var old=second with {CreditPendingAtLink=null,SpendPendingAtLink=null};
        b.Run("UPDATE sync_link SET data=$0 WHERE wallet=$1",Ledger.Pack(old),link.WalletId);
        await join.RunAsync();
        await source.RunAsync();
        check(a.Snapshot("p") is {Wallet.PastSpent:20,SpendPending:false,Wallet.Credit:5},
            "an existing skipped-zero link repairs the comparable axis on first full pull");
        check(b.Snapshot("p") is {Wallet.PastCredit:0,CreditPending:true} && a.Snapshot("p").CreditPending,
            "a day straddling the later login stays pending on both devices and is never counted twice");
    }
}
