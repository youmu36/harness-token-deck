using Deck;

static partial class SyncChecks
{
    static async Task IndependentUsage(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        var time=new ManualClock();
        time.Set("2026-12-01T10:00:00+08:00");
        var space=Ledger.Id();
        var store=new MemorySyncStore();
        using var publisher=new Ledger(Scenario.Folder(root,"sync-usage-only"),time);
        using var observer=new Ledger(Scenario.Folder(root,"sync-usage-receiver"),time);
        publisher.Configure("Codex",Scenario.Folder(root,"sync-usage-logs"),true,false,true);
        publisher.Model("visible", "待分组",Scenario.Standard);
        publisher.Create(new("private","不共享的供应商","USD"),123);
        publisher.Switch("Codex",publisher.Publish("private","折扣",.25m,["visible"]).Id);
        time.Step(1);
        publisher.Live("Codex",new("first","one","visible",publisher.Now,new(1000,750,0,50),1000));
        publisher.Switch("Codex",null);
        time.Step(1);
        publisher.Live("Codex",new("second","two","visible",publisher.Now,new(200,0,0,50),3000));
        publisher.Summarize();
        publisher.ConnectSync(space,new("source",DailyUsage:true));
        observer.ConnectSync(space,new("receiver"));
        var send=new SyncCoordinator(publisher,store);
        var get=new SyncCoordinator(observer,store);
        await send.RunAsync();await get.RunAsync();
        var mine=publisher.Identity!;
        var summary=observer.DeviceUsage(new());
        check(summary.Total is {Tokens:1050,Tps:50,HitPercent:75} && summary.Models.Length==0 &&
            observer.DiscoverWallets().Length==0 && observer.PricingSources().Length==0 &&
            publisher.LastHead(mine,mine.Device,mine.Lineage)!.Files.Single().WalletId=="usage",
            "pre-existing assigned usage syncs independently without provider, model or wallet disclosure");
        async Task Amend(string operation)
        {
            var plan=publisher.PreviewAction(new("usage",operation,"2026-12"));
            var run=new SyncCoordinator(publisher,store,actionId:plan.Id);
            await run.RunAsync();await get.RunAsync(pullOnly:true);
        }
        await Amend("withdraw");
        check(observer.DeviceUsage(new()).Count==0,"withdraw one source month without changing the original ledger");
        await Amend("replace");
        check(observer.DeviceUsage(new()).Total.Tokens==1050,"explicit reauthorization restores a withdrawn month exactly once");
        publisher.ChangeSync(mine.Settings with {Models=true,Unassigned=true});
        await send.RunAsync();await get.RunAsync();
        check(observer.DeviceUsage(new(Source:"Codex",Model:"visible")).Total is {Tokens:1300,Unknown:1,Tps:25,HitPercent:62.5m},
            "unassigned opt-in includes unpriced usage without diluting precision");
        observer.ExcludeUsage(mine.Device,mine.Lineage,"Codex","2026-12-01","2026-12-01",true);
        check(observer.DeviceUsage(new()).Count==0,"device usage honors per-source overlap exclusions");
        observer.ExcludeUsage(mine.Device,mine.Lineage,"Codex","2026-12-01","2026-12-01",false);
        publisher.ChangeSync(new("source",Pricing:true));
        await send.RunAsync();
        var file=store.Files.Keys.Single(k=>k.Contains("/pricing-"));
        var valid=store.Files[file];
        store.Files[file]=[1];
        try{await get.RunAsync();throw new Exception("corrupt price page accepted");}
        catch(InvalidDataException)
        {
            check(observer.DeviceUsage(new()).Count==0 && observer.PricingSources().Length==0,
                "a missing price page cannot prevent an independent report withdrawal");
        }
        store.Files[file]=valid;
        await get.RunAsync();
        check(observer.DeviceUsage(new()).Count==0,"revoked independent usage disappears from the current report");
        var prices=observer.PreviewPricing(observer.PricingSources().Single());
        observer.ImportPricing(new(prices.Id,["visible"],[new(0,null,["折扣"])],false));
        var offer=observer.Version((string)observer.One("SELECT id FROM versions")!);
        check(offer.Factor==.25m && observer.Snapshot(offer.Provider).Balance==0 && observer.SyncLinks().Length==0 &&
            !observer.HasSyncPending,"import can create a supplier without silently linking a wallet or enabling uploads");
        reject(()=>observer.DeviceUsage(new(First:"2026-12-31",Last:"2026-12-01")),"reversed dates rejected");
    }

    static void UpgradeBackups(string root,Action<bool,string> check)
    {
        var folder=Scenario.Folder(root,"sync-112");
        var space=Ledger.Id();
        var clock=new ManualClock();
        clock.Set("2026-12-03T12:00:00+08:00");
        string wallet;
        using(var seed=new Ledger(folder,clock))
        {
            seed.Create(new("p","old","USD"),9);
            seed.Fund("payment","p",1,0,null,null);
            seed.ConnectSync(space,new("legacy"));
            var linked=seed.ConfirmLink(seed.PreviewLink("p","旧版").PreviewId,"seed");
            wallet=linked.WalletId;
            seed.Run("""
                UPDATE sync_link SET data=json_remove(data,'$.backup');
                UPDATE sync_identity SET settings=json_remove(settings,'$.dailyUsage','$.pricing');
                DELETE FROM config WHERE k LIKE 'wallet:import:%' OR k LIKE 'sync:publisher:%' OR k LIKE 'sync:retained:%';
                DROP TABLE book_credit; DROP TABLE book_spend; DROP TABLE book_entry; DROP TABLE book_file; DROP TABLE wallet_peer;
                PRAGMA user_version=112;
                """);
        }
        using var db=new Ledger(folder,clock);
        check(db.Identity!.Settings is {Pricing:false,DailyUsage:false} && !db.SyncLinks().Single().Backup &&
            db.ExportMonth(wallet,"2026-12").Days.Single().Money!.Entries==null && db.Snapshot("p").Balance==10,
            "112 migration preserves balances and never silently expands old upload permissions");
        db.UpgradeBackup("p",wallet);
        check(db.ExportMonth(wallet,"2026-12").Days.Single().Money!.Entries!.Single().Credit==1 &&
            db.SyncLinks().Single().WalletId==wallet && db.HasSyncPending,"explicit upgrade reuses wallet identity and stages history");
    }
}
