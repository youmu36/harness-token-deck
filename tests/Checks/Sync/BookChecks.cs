using Deck;
using static WalletCases;

static class BookChecks
{
    internal static async Task Run(string root,Action<bool,string> check)
    {
        var clock=new ManualClock();
        clock.Set("2026-12-26T10:00:00Z");
        var store=new MemorySyncStore();
        var space=Ledger.Id();
        Ledger Device(string name)
        {
            var db=new Ledger(Scenario.Folder(root,"book-"+name),clock);
            db.ConnectSync(space,new(name,MatchAccounts:true));
            return db;
        }
        using var a=Device("A");
        using var b=Device("B");
        using var c=Device("C");
        a.Create(new("a","private","USD"));a.Upgrade("a",100,0);
        var link=a.ConfirmLink(a.PreviewLink("a","供应商",modern:true).PreviewId,"link");
        var id=link.WalletId;
        var send=new SyncCoordinator(a,store);
        var receive=new SyncCoordinator(b,store);
        var visitor=new SyncCoordinator(c,store);
        var created=await send.RunAsync();
        check(created.Uploaded==1 && !a.HasSyncPending && store.Files.Keys.All(k=>k.StartsWith("wallets-v5/")),
            "first isolated wallet publishes one packet without usage or price pages");
        var view=await receive.RunAsync(pullOnly:true);
        var restored=b.ConfirmLink(b.PreviewRestore(id,"副本").PreviewId,"restore");
        check(view.Uploaded==0 && !b.HasSyncPending && b.Identity!.Sequence==0 && b.LocalAmounts(restored.Provider)==new BookAmounts(0,0),
            "restoration does not post a receipt, usage, dirty publication or publisher marker");
        clock.Step(60);
        b.Upgrade(restored.Provider,90,0);
        check(b.SyncLinks().Single().WalletId==id && b.Remote(restored.Provider)!.Last!.Balance==90 &&
            b.Observations(restored.Provider).All(e=>e.Observation.Debit==null),"same owner login establishes independent reading baseline");
        void Usage(Ledger db,SyncLink l,int amount)
        {
            var name=l.Provider;
            db.Configure("Codex",Scenario.Folder(root,name+"-input"),true,false,true);
            db.Model("book-model","待分组",new("USD",1000,new(1,1,1,1)));
            db.Switch("Codex",db.Publish(name,"基础组",1,["book-model"]).Id);
            clock.Step(1);
            db.Live("Codex",new(name+"-1",name,"book-model",db.Now,new(10000,0,0,0)));
            clock.Step(1);
            db.Live("Codex",new(name+"-2",name,"book-model",db.Now,new((amount-10)*1000,0,0,0)));
        }
        Usage(a,link,30);Usage(b,restored,20);
        a.Observe(a.Remote("a")!,new(a.Now,180,0,500000));
        b.Observe(b.Remote(restored.Provider)!,new(b.Now,110,0,500000));
        check(a.LocalAmounts("a") is {Credit:80,Spend:30} && b.LocalAmounts(restored.Provider) is {Credit:20,Spend:20},
            "device amounts follow live charges and posted deposits, independent of site balance");
        await send.RunAsync();await receive.RunAsync();await send.RunAsync(pullOnly:true);
        async Task Manage(Ledger db,SupplierEdit edit)
        {
            var preview=db.PreviewSupplier(edit);
            var job=new SyncCoordinator(db,store,management:preview.Id);
            check((await job.RunAsync()).Uploaded==1,"explicit calibration uploads exactly one packet");
        }
        var combined=a.SupplierBook(id)!;
        check(combined.Days is [{Spend:50,Credit:100}] && combined.Totals is {Spend.Value:50,Credit.Value:100},
            "same-day consumption and deposits on two machines produce a single cloud day");
        check(combined.History.All(p=>p.Wallet.Balance==null && p.Wallet.ObservedAt==0 && p.Changes.Length<=2 && p.Changes.All(x=>x.Original==null &&
            (x.Occurred+p.Wallet.Offset*60000L)%86400000==0 && x.Stamp==p.Stamp)),
            "V5 publishes daily amounts without source times or transaction identifiers");
        await Manage(a,new(id,120,null));
        var deposit=b.Observations(restored.Provider).Single(f=>f.Mark!=null).Observation;
        b.Annotate(deposit.Id,new("混合",15),expected:deposit.Revision);
        var prior=store.Writes;
        await receive.RunAsync(pullOnly:true);
        check(store.Writes==prior && b.HasSyncPending,"pull-only preserves original local work");
        await receive.RunAsync();await receive.RunAsync();
        check(b.SupplierBook(id)?.Totals is {Credit.Value:115,Spend.Value:50},"one net correction across repeated delivery");
        clock.Step(7200);
        var noon=b.Now;
        await Manage(b,new(id,null,53));
        await send.RunAsync(pullOnly:true);
        check(a.SupplierBook(id) is {Totals.Spend.Value:53,Days:[{Spend:50,Credit:95}]},
            "a manual target changes the cumulative value but does not invent an entry for today");
        clock.Step(3600);
        var w=a.DiscoverWallets().Single();
        BookPacket Packet(string device,BookChange[] changes,BookTarget[] targets)=>new(5,space,w,device,Ledger.Id(),1,
            Ledger.Id(),null,a.Now,targets,changes);
        BookChange Spend(decimal amount,long stamp)=>new(Ledger.Id(),"spend",amount,stamp,a.Now,"usage");
        var all=a.SupplierBook(id)!.History;
        var changes=Packet(Ledger.Id(),[Spend(5,a.Now),Spend(-1,a.Now)],[]);
        var expected=BookMerge.Resolve([..all,changes,changes]);
        check(expected is {Credit.Value:115,Spend.Value:57} &&
            BookMerge.Resolve(all.Reverse().Prepend(changes)).Spend.Value==57,"original time, inclusive boundary, late rows and duplicate correction");
        await store.CreateAsync(BookMerge.PathFor(changes),SyncFormat.Encode(changes),default);
        await visitor.RunAsync(pullOnly:true);
        var snapshot=c.ConfirmLink(c.PreviewRestore(id,"未订阅").PreviewId,"once",false);
        await Manage(c,new(id,118,null));
        check(c.SyncLinks().Length==0 && c.LocalAmounts(snapshot.Provider)==new BookAmounts(0,0) &&
            c.SupplierBook(id)?.Totals is {Credit.Value:118,Spend.Value:57} && a.LocalAmounts("a").Spend==30 &&
            b.LocalAmounts(restored.Provider).Credit==15,"three devices, independent totals after one-time recovery");
        var totals=c.SupplierBook(id)!;
        BookPacket Target(decimal value)=>Packet(Ledger.Id(),[],[new("credit",118,value,null,
            totals.History.Where(p=>p.Changes.Any(x=>x.Axis=="credit")).Select(p=>p.Id).ToArray(),totals.Totals.Credit.Tips,"manual")]);
        var conflict=BookMerge.Resolve([..totals.History,Target(123),Target(125)]);
        check(conflict is {Credit:{Conflict:true,Value:118},Spend:{Conflict:false,Value:57}},"concurrent edits preserve common confirmed target");
        var packets=new[]
        {
            Packet(Ledger.Id(),[],[new("credit",0,120,null,[],[],"initial"),new("spend",0,50,null,[],[],"initial")]),
            Packet(Ledger.Id(),[new(Ledger.Id(),"credit",-5,noon-1,noon,"correct")],[]),
            Packet(Ledger.Id(),[Spend(-2,noon-1)],[]),
            Packet(Ledger.Id(),[Spend(3,noon)],[]),
            Packet(Ledger.Id(),[Spend(5,noon+1)],[]),
            Packet(Ledger.Id(),[Spend(-1,noon+1)],[])
        };
        var adoption=Packet(Ledger.Id(),[],[new("spend",50,53,noon,[],[packets[0].Id],"site")]);
        int permutations=0;
        void Permute(int start)
        {
            if(start==packets.Length)
            {
                var ordered=BookMerge.Resolve(packets.Append(adoption).Append(packets[0]));
                if(ordered is not {Credit.Value:115,Spend.Value:57})throw new Exception("non-deterministic merge");
                permutations++;
                return;
            }
            for(int i=start;i<packets.Length;i++)
            {
                (packets[start],packets[i])=(packets[i],packets[start]);
                Permute(start+1);
                (packets[start],packets[i])=(packets[i],packets[start]);
            }
        }
        Permute(0);
        check(permutations==720,"720 permutations, cutoff, negative adjustment and duplicate replay");
        var zero=BookMerge.Resolve([..totals.History,Target(0)]);
        check(zero is {Credit.Value:0,Spend.Value:57},"zero target adjusts only selected field");
        var revised=Packet(Ledger.Id(),[],[new("spend",50,51,noon+2,[],[packets[0].Id],"site")]);
        check(BookMerge.Resolve([..packets,revised,adoption]).Spend.Value==51,"newer lower site reading takes precedence");
        var disputed=Packet(Ledger.Id(),[],[new("spend",50,54,noon,[],[packets[0].Id],"site")]);
        check(BookMerge.Resolve([packets[0],adoption,disputed]).Spend is {Conflict:true,Value:50},
            "conflicting readings with equal cutoff retain the common value");
        var again=c.PreviewRestore(id,"另一副本");
        check(again.Supplier?.Spend.Value==57 && c.CloudOptions("").Any(x=>x.WalletId==id),"prior local publisher never hides backup");
        var before=a.PlanMerge("wallets");
        clock.Step(86400);
        a.Observe(a.Remote("a")!,new(a.Now,181,0,500000));
        try{await new SyncCoordinator(a,store,selection:"wallets",preview:before.Id).RunAsync();throw new Exception("stale preview");}
        catch(InvalidDataException){check(a.HasSyncPending,"stale operation cannot flush later local changes");}
        store.After=path=>{if(path.StartsWith("wallets-v5/"))throw new IOException("lost acknowledgement");};
        var lost=await send.RunAsync();
        store.After=null;
        var written=store.Writes;
        await send.RunAsync();
        check(lost.Issue!=null && !a.HasSyncPending && store.Writes==written && a.SupplierBook(id)!.Totals.Credit.Value==119,
            "lost acknowledgement is reconciled without a second contribution");
        check(a.SupplierBook(id)!.Days is [{Spend:0,Credit:1},{Spend:54,Credit:95}],
            "late changes merge on their accounting day and a retried next day is recorded once");
        await OpeningDays(root,clock,check);
        await UpgradeCredit(root,clock,check);
        await MigrateDays(root,clock,check);
    }

    static async Task OpeningDays(string root,ManualClock clock,Action<bool,string> check)
    {
        var store=new MemorySyncStore();
        using var db=new Ledger(Scenario.Folder(root,"book-initial"),clock);
        db.ConnectSync(Ledger.Id(),new("first"));
        db.Create(new("p","本机","USD"));
        db.Fund("1","p",12.345678m,4,null,null,"private note");
        db.Fund("2","p",3,0,null,null);
        var link=db.ConfirmLink(db.PreviewLink("p","开账",modern:true).PreviewId,"new");
        clock.Step(86400);
        db.Fund("3","p",1,0,null,null);
        var send=new SyncCoordinator(db,store);
        await send.RunAsync();
        var id=link.WalletId;
        check(db.SupplierBook(id) is {Days:[{Credit:1},{Credit:15.345678m}],Totals.Credit.Value:16.345678m}
            && !System.Text.Encoding.UTF8.GetString(store.Files.Single().Value).Contains("private note"),
            "initial days include pre-link activity and post-link additions once, excluding gifts and notes");
        var preview=db.PreviewSupplier(new(id,0,45.000001m));
        await new SyncCoordinator(db,store,management:preview.Id).RunAsync();
        db.Fund("1","p",10,6.345678m,null,null);
        db.Fund("4","p",5,0,null,null);
        await send.RunAsync();await send.RunAsync();
        check(db.LocalAmounts("p").Credit==19 && db.SupplierBook(id) is
            {Days:[{Credit:6},{Credit:13}],Totals:{Credit.Value:2.654322m,Spend.Value:45.000001m}},
            "zero and high precision targets leave local amounts and daily records independent of calibration");
    }

    static async Task UpgradeCredit(string root,ManualClock clock,Action<bool,string> check)
    {
        var folder=Scenario.Folder(root,"early-114");
        var store=new MemorySyncStore();
        using(var db=new Ledger(folder,clock))
        {
            db.ConnectSync(Ledger.Id(),new("device"));
            foreach(var name in new[]{"observed","edited"})
            {
                db.Create(new(name,name,"USD"));
                db.Upgrade(name);
                clock.Step(60);
                db.Observe(db.Remote(name)!,new(db.Now,85,0,500000));
            }
            var period=db.Period("observed").Id;
            db.Run("DELETE FROM book_entry WHERE period=$0; DELETE FROM config WHERE k='book-credit-ready' OR k=$1",period,"book:"+period);
            db.Run("UPDATE config SET v=$0 WHERE k=$1",Ledger.Pack(db.LocalAmounts("edited") with {Credit=7}),"book:"+db.Period("edited").Id);
            db.ConfirmLink(db.PreviewLink("observed","旧钱包",modern:true).PreviewId,"old");
            await new SyncCoordinator(db,store).RunAsync();
        }
        using var repaired=new Ledger(folder,clock);
        check(repaired.LocalAmounts("observed").Credit==5 && repaired.LocalAmounts("edited").Credit==7 && !repaired.HasSyncPending,
            "early 114 opens with observed principal, preserving explicit values without republishing pre-upgrade deposits");
    }

    static async Task MigrateDays(string root,ManualClock clock,Action<bool,string> check)
    {
        using var db=new Ledger(Scenario.Folder(root,"book-migration"),clock);
        db.ConnectSync(Ledger.Id(),new("migration"));
        db.Create(new("p","old","USD"),100,20,5);
        db.Fund("first","p",6,1,null,null);
        var store=new MemorySyncStore();
        var sync=new SyncCoordinator(db,store);
        var link=db.ConfirmLink(db.PreviewLink("p","迁移").PreviewId,"legacy");
        await sync.RunAsync();
        db.MigrateBook("p",link.WalletId,db.Snapshot("p").Revision);
        clock.Step(86400);
        db.Fund("second","p",4,0,null,null);
        await sync.RunAsync();
        check(db.SupplierBook(link.WalletId) is {Totals:{Credit.Value:30,Spend.Value:5},Days:[{Credit:4},{Credit:6}]},
            "legacy history and daily amounts survive migration plus a deposit before first publication");
    }
}
