using Deck;
using static WalletCases;

static partial class SyncChecks
{
    static async Task OpeningBoundary(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        var time=new ManualClock();time.Set("2026-12-20T08:00:00+08:00");
        var store=new MemorySyncStore();
        var space=Ledger.Id();
        Ledger Open(string name)
        {
            var db=new Ledger(Scenario.Folder(root,name),time);
            db.Create(new("site",name,"USD"));
            db.ConnectSync(space,new(name));
            return db;
        }
        using var older=Open("earlier-login");
        using var owner=Open("shared-opening");
        older.Upgrade("site",100,null,credit:100,spend:0);
        void Add(decimal balance,decimal paid)
        {
            older.Observe(older.Remote("site")!,new(older.Now,balance,null,500000));
            older.Annotate(older.Observations("site").First(f=>f.Mark!=null).Observation.Id,new("充值",Paid:paid,Unit:"CNY"));
        }
        time.Step(600);
        Add(105,30);
        time.Step(86400);
        Add(115,60);
        time.Step(60);
        owner.Upgrade("site",115,null,credit:115,spend:0);
        var link=owner.ConfirmLink(owner.PreviewLink("site","共享").PreviewId,"start");
        var source=new SyncCoordinator(owner,store);
        var join=new SyncCoordinator(older,store);
        await source.RunAsync();
        await join.RunAsync(pullOnly:true);

        var preview=older.PreviewLink("site","早期",link.WalletId);
        older.ConfirmLink(preview.PreviewId,"join");
        check(older.Snapshot("site") is {Balance:115,Wallet.PastCredit:115} &&
            older.ExportWallet(older.SyncLinks().Single()).Balance==null,"pre-opening readings are private and cannot block a link");
        older.Observe(older.Remote("site")!,new(older.Now,115,null,500000));
        var cutoff=owner.Period("site").Start;
        time.Step(60);
        Add(118,18);
        time.Step(60);
        older.Reconcile("site",cutoff-50000,cutoff,9,true);
        older.Reconcile("site",cutoff+1,cutoff+1000,1,true);
        await join.RunAsync();
        await source.RunAsync();
        var view=owner.DeviceView("site");
        check(view is {TotalCredit:118,Credit:3,TotalSpent:1,Actual:1,PartialDays:1} && view.Paid["CNY"]==18 &&
            older.Snapshot("site").Wallet is {Credit:3,PastCredit:115,TotalCredit:118} &&
            owner.Snapshot("site").Wallet==older.Snapshot("site").Wallet,
            "no remote credits, payments or charges before the shared opening are counted twice");
        check(older.ExportMonth(link.WalletId,"2026-12").Days.Where(d=>d.Stream=="remoteDay").Single().Day=="2026-12-21",
            "old remote days outside the shared period remain private");
    }
}
