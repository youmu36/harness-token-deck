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
        var link=a.ConfirmLink(a.PreviewLink("a","供应商",modern:true,shareReading:true).PreviewId,"link");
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
        void Edit(Ledger db,SyncLink l,decimal? credit,decimal? spend)
        {
            var cmd=new BookEdit(l.Provider,l.LocalPeriod,db.LocalAmounts(l.Provider).Revision,credit,spend,Ledger.Id());
            db.EditDevice(cmd);db.EditDevice(cmd);
        }
        Edit(a,link,80,30);Edit(b,restored,20,20);
        await send.RunAsync();await receive.RunAsync();await send.RunAsync(pullOnly:true);
        async Task Manage(Ledger db,SupplierEdit edit)
        {
            var preview=db.PreviewSupplier(edit);
            var job=new SyncCoordinator(db,store,management:preview.Id);
            check((await job.RunAsync()).Uploaded==1,"explicit calibration uploads exactly one packet");
        }
        await Manage(a,new(id,120,null));
        Edit(b,restored,15,null);
        var prior=store.Writes;
        await receive.RunAsync(pullOnly:true);
        check(store.Writes==prior && b.HasSyncPending,"pull-only preserves original local work");
        await receive.RunAsync();await receive.RunAsync();
        check(b.SupplierBook(id)?.Totals is {Credit.Value:115,Spend.Value:50},"one net correction across repeated delivery");
        clock.Step(7200);
        var noon=b.Now;
        b.Observe(b.Remote(restored.Provider)!,new(noon,60,53,500000));
        await Manage(b,new(id,null,53,SpendThrough:noon,Site:true));
        await send.RunAsync(pullOnly:true);
        Edit(a,link,null,28);
        await send.RunAsync();
        check(a.SupplierBook(id)?.Totals.Spend.Value==53,"unallocated correction cannot re-open website coverage");
        clock.Step(3600);
        var w=a.DiscoverWallets().Single();
        BookPacket Packet(string device,BookChange[] changes,BookTarget[] targets)=>new(5,space,w,device,Ledger.Id(),1,
            Ledger.Id(),null,a.Now,targets,changes);
        BookChange Spend(decimal amount,long stamp)=>new(Ledger.Id(),"spend",amount,stamp,a.Now,"usage");
        var all=a.SupplierBook(id)!.History;
        var changes=Packet(Ledger.Id(),[Spend(3,noon-1),Spend(3,noon),Spend(5,a.Now),Spend(-1,a.Now)],[]);
        var expected=BookMerge.Resolve([..all,changes,changes]);
        check(expected is {Credit.Value:115,Spend.Value:57} &&
            BookMerge.Resolve(all.Reverse().Prepend(changes)).Spend.Value==57,"original time, inclusive boundary, late rows and duplicate correction");
        await store.CreateAsync(BookMerge.PathFor(changes),SyncFormat.Encode(changes),default);
        await visitor.RunAsync(pullOnly:true);
        var snapshot=c.ConfirmLink(c.PreviewRestore(id,"未订阅").PreviewId,"once",false);
        await Manage(c,new(id,118,null));
        check(c.SyncLinks().Length==0 && c.LocalAmounts(snapshot.Provider)==new BookAmounts(0,0) &&
            c.SupplierBook(id)?.Totals is {Credit.Value:118,Spend.Value:57} && a.LocalAmounts("a").Spend==28 &&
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
        Edit(a,link,81,null);
        try{await new SyncCoordinator(a,store,selection:"wallets",preview:before.Id).RunAsync();throw new Exception("stale preview");}
        catch(InvalidDataException){check(a.HasSyncPending,"stale operation cannot flush later local changes");}
        store.After=path=>{if(path.StartsWith("wallets-v5/"))throw new IOException("lost acknowledgement");};
        var lost=await send.RunAsync();
        store.After=null;
        var written=store.Writes;
        await send.RunAsync();
        check(lost.Issue!=null && !a.HasSyncPending && store.Writes==written && a.SupplierBook(id)!.Totals.Credit.Value==119,
            "lost acknowledgement is reconciled without a second contribution");
    }
}
