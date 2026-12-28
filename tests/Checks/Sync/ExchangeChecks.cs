using Deck;
using static WalletCases;

static partial class SyncChecks
{
    static async Task Exchange(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        var time=new ManualClock();time.Set("2026-12-26T12:00:00+08:00");
        var space=Ledger.Id();
        var store=new MemorySyncStore();
        Ledger Open(string name,decimal balance)
        {
            var db=new Ledger(Scenario.Folder(root,name),time);
            db.Create(new("p",name,"USD"),balance);
            db.Configure("Codex",Scenario.Folder(root,name+"-logs"),true,false,true);
            db.Model("m","待分组",new("USD",1000,new(1,1,1,1)));
            db.Switch("Codex",db.Publish("p","g",1,["m"]).Id);
            db.ConnectSync(space,new(name));
            return db;
        }
        using var a=Open("office",100);
        using var b=Open("home",0);
        var source=new SyncCoordinator(a,store);
        var target=new SyncCoordinator(b,store);
        var link=a.ConfirmLink(a.PreviewLink("p","共享钱包").PreviewId,"a");
        time.Step(2);
        a.Live("Codex",new("a","A","m",a.Now,new(3000,0,0,0)));
        b.Live("Codex",new("b","B","m",b.Now,new(2000,0,0,0)));
        await source.RunAsync();
        await target.RunAsync();
        var preview=b.PreviewLink("p","家用",link.WalletId);
        check(preview.Opening==100 && b.SyncLinks().Length==0,"discovery reads metadata only; preview reuses shared opening");
        b.ConfirmLink(preview.PreviewId,"b");
        await target.RunAsync();
        await source.RunAsync();
        var office=a.DeviceView("p");var home=b.DeviceView("p");
        check(office.Balance==95 && home.Balance==95 && office.Tokens==5000 && home.Tokens==5000 && home.Pending==5 &&
            a.WalletOf("p").Balance==97 && b.WalletOf("p").Balance==-2,"two ledgers share one opening without mutating local facts");
        store.Reverse=true;
        var writes=store.Writes;var reads=store.Reads;
        await source.RunAsync();await target.RunAsync();
        check(store.Writes==writes && store.Reads==reads,"idle pass reuses cached headers and month payloads");
        b.Correct("p","历史充值",0,125,false,95,true,null);
        a.Correct("p","历史充值",0,128,false,95,true,null);
        await Task.WhenAll(target.RunAsync(),source.RunAsync());
        await source.RunAsync();await target.RunAsync();
        var conflict=a.SyncConflicts().Single();
        check(b.SyncConflicts().Length==1 && conflict.Common==0 && a.DeviceView("p").TotalCredit==0,
            "offline edits retain both proposals and the last shared value");
        a.ResolveSync(link.WalletId,conflict.Field,conflict.Options.Select(v=>v.Id).ToArray(),128);
        await source.RunAsync();await target.RunAsync();
        check(b.SyncConflicts().Length==0 && b.DeviceView("p").TotalCredit==128,"reviewed merge converges regardless of listing order");
        var peer=a.SyncStatus().Devices.Single();
        a.ExcludeUsage(peer.Device,peer.Lineage,"Codex","2026-12-26","2026-12-26",true);
        check(a.DeviceView("p").Tokens==3000,"overlapping source excluded by device and date");
        a.ExcludeUsage(peer.Device,peer.Lineage,"Codex","2026-12-26","2026-12-26",false);
        check(store.Pages>10 && a.DeviceView("p",peer.Device).Tokens==2000,"paged device selection is a local read");
        time.Step(86400);
        await source.RunAsync();await target.RunAsync();await source.RunAsync();
        var calibration=a.PreviewSharedBalance("p","2026-12-26",90);
        check(calibration.Before==95 && calibration.Delta==-5,"shared close uses all device debits, including pending spend once");
        a.ConfirmSharedBalance(calibration.PreviewId,"balance-1");
        a.ConfirmSharedBalance(calibration.PreviewId,"balance-1");
        await source.RunAsync();await target.RunAsync();
        check(a.DeviceView("p").Balance==90 && b.DeviceView("p").Balance==90 && a.WalletOf("p").Balance==97,
            "shared balance target applies once and never mutates local fact totals");
        var expired=a.PreviewSharedBalance("p","2026-12-26",88);
        a.Fund("new-day","p",1,0,null,null);
        reject(()=>a.ConfirmSharedBalance(expired.PreviewId,"balance-2"),"new local change invalidates a shared calibration");
        await source.RunAsync();
        time.Step(-86400);
        b.Fund("late","p",2,0,null,null);
        time.Step(86400);
        await target.RunAsync();await source.RunAsync();
        check(a.DeviceView("p") is {Balance:91,Recalculated:-2,CalibrationDay:"2026-12-26"} &&
            a.Snapshot("p") is {Balance:91,Recalculated:-2,CalibrationDay:"2026-12-26"},
            "a late earlier receipt revises the difference, while later credits still increase balance");
        await Faults(root,time,check);
        a.DisconnectSync();
        a.ConnectSync(Ledger.Id(),new("换号"));
        check(a.SyncLinks().Length==0 && a.SyncStatus().Devices.Length==0 && a.DiscoverWallets().Length==0,
            "account switching isolates all cached heads and links");
        reject(()=>a.ConfirmLink(preview.PreviewId,"b"),"a different space cannot replay a link preview");
    }
}
