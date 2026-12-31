using Deck;
using static WalletCases;

static class SplitBookChecks
{
    internal static async Task Run(string root,Action<bool,string> check)
    {
        var clock=new ManualClock();
        clock.Set("2026-12-31T10:00:00Z");
        var store=new MemorySyncStore();
        var space=Ledger.Id();
        Ledger Device(string name)
        {
            var db=new Ledger(Scenario.Folder(root,"split-"+name),clock);
            db.ConnectSync(space,new(name,MatchAccounts:true));
            db.Create(new(name,name,"USD"));
            return db;
        }

        using var a=Device("A");using var b=Device("B");
        a.Upgrade("A",100);b.Upgrade("B",100);
        var send=new SyncCoordinator(a,store);
        var receive=new SyncCoordinator(b,store);
        clock.Step(1);
        var link=a.ConfirmLink(a.PreviewLink("A","我的云账本",modern:true,opening:new("zero")).PreviewId,"a");
        var id=link.WalletId;
        await send.RunAsync();
        await receive.RunAsync(pullOnly:true);
        var peer=b.ConfirmLink(b.PreviewLink("B","我的云账本",id).PreviewId,"b");
        check(peer.Split && a.SupplierBook(id)!.Totals.Credit.Value==0,"V6 starts empty and peers inherit its baseline");
        clock.Step(61);
        a.BeginPollTracking();b.BeginPollTracking();
        void Read(Ledger db,string name,decimal balance,decimal used=0)=>db.Observe(db.Remote(name)!,new(db.Now,balance,used,500000));
        Read(a,"A",120);Read(b,"B",120);
        check(a.NextReceipt()==null && b.NextReceipt()==null && a.LocalAmounts("A").Credit==0 &&
            a.Observations("A").All(x=>x.Mark==null),"cold balance increase creates no orders, classifications or queries");
        await send.RunAsync();await receive.RunAsync();await send.RunAsync(pullOnly:true);
        var pending=a.SupplierBook(id)!;
        var item=SplitRows.Project(pending.History,"credit").Single();
        check(item.Kind=="pending" && item.Gross==20 && pending.Totals.Credit.Value==0,"two cold observations share one unposted review");
        a.DecideCheck(new("A",link.LocalPeriod,"credit",item.Id,0,"local",20));
        await send.RunAsync();await receive.RunAsync(pullOnly:true);
        check(b.SupplierBook(id)!.Totals.Credit.Value==20 && SplitRows.Project(b.SupplierBook(id)!.History,"credit").Single().Kind=="local",
            "one shared decision counts once");
        clock.Step(70);
        Read(a,"A",140);Read(b,"B",140);
        var when=a.Now-1000;
        clock.Step(31);
        void Orders(Ledger db)
        {
            var run=db.ClaimReceipt()!;
            db.FinishReceipt(run,new("42",[new("new:101",when,10,"order"),new("new:102",when,10,"order")],"ok"));
        }
        Orders(a);Orders(b);
        await send.RunAsync();await receive.RunAsync();await send.RunAsync(pullOnly:true);
        var merged=a.SupplierBook(id)!;
        check(merged.Totals.Credit.Value==40 && merged.Days.Single().Credit==40 &&
            store.Files.Keys.Any(path=>path.Contains("充值_我的云账本_2026-12-31_USD_PC-")),
            "same-second equal orders count separately, each credited once across two devices");
        var preview=a.PreviewSupplier(new(id,50,null));
        await new SyncCoordinator(a,store,management:preview.Id).RunAsync();
        foreach(var (db,name) in new[]{(a,"A"),(b,"B")})
        {
            var record=db.Observations(name).First(x=>x.Mark!=null).Observation;
            db.Annotate(record.Id,new("混合",8),expected:record.Revision);
        }
        await send.RunAsync();await receive.RunAsync();await send.RunAsync(pullOnly:true);
        check(a.SupplierBook(id) is {Totals.Credit.Value:48,Days:[{Credit:38}]},
            "two devices correcting the same order after calibration change principal only once");
        void Usage(Ledger db,string name,string key)
        {
            db.Configure("Codex",Scenario.Folder(root,"split-input-"+name),true,false,true);
            db.Model("split-test","待分组",new("USD",1000,new(1,1,1,1)));
            db.Switch("Codex",db.Publish(name,"基础组",1,["split-test"]).Id);
            clock.Step(1);
            db.Live("Codex",new(key,"shared","split-test",db.Now,new(5000,0,0,0)));
        }
        Usage(a,"A","same-request");Usage(b,"B","same-request");
        var calibration=a.PreviewSupplier(new(id,60,null));
        await receive.RunAsync();
        await new SyncCoordinator(a,store,management:calibration.Id).RunAsync();
        await send.RunAsync();await receive.RunAsync(pullOnly:true);
        check(b.SupplierBook(id) is {Totals:{Credit.Value:60,Spend.Value:5}},
            "peer spend does not invalidate credit preview, duplicate requests counted once");
        clock.Step(5);
        Read(a,"A",135,5);
        await send.RunAsync();
        check(a.SupplierBook(id)!.Totals.Spend.Value==5,"observed debit never recharges real usage");
        clock.Step(60);
        a.BeginPollTracking();
        Read(a,"A",131,9);
        var pendingDebit=a.Outstanding(a.Period("A")).Single(c=>c.Axis=="spend").Entry;
        a.DecideCheck(new("A",link.LocalPeriod,"spend",pendingDebit.Id,0,"local",4));
        await send.RunAsync();
        check(a.SupplierBook(id)!.Totals.Spend.Value==9,"supplement is counted while local logs are missing");
        a.Live("Codex",new("delayed","shared","split-test",a.Now-1000,new(4000,0,0,0)));
        await send.RunAsync();
        check(a.SupplierBook(id)!.Totals.Spend.Value==9 && !a.Outstanding(a.Period("A")).Any(c=>c.Axis=="spend"),
            "late logged usage replaces the provision and retains the original total");
        var newIssue=new BookRow(Ledger.Id(),a.Now,0,0,"pending",From:a.Now-1000,Gross:20,Balance:120);
        var decided=newIssue with {Amount=20,Revision=1,Kind="local",Owner="A"};
        var disagreement=newIssue with {Revision=1,Kind="known"};
        check(SplitRows.Resolve([newIssue,decided,disagreement]).Single() is {Kind:"conflict",Amount:0} &&
            SplitRows.Resolve([disagreement,decided,newIssue,decided with {Revision=2}]).Single().Amount==20,
            "offline disagreement is held until a higher revision resolves it");
        var physical=Scenario.Folder(root,"split-physical");
        var folder=new OneDriveFolder(physical,"test");
        await folder.Open(null,default);
        using var local=new Ledger(Scenario.Folder(root,"split-ser"));
        local.ConnectSync(folder.Space,new("PC",Transport:"folder"));
        local.Create(new("l","local","USD"));
        local.Fund("old","l",80,0,null,null);
        var period=local.Period("l");
        local.SetLocalHistory("l",period.Id,period.Revision,new(300,200));
        var fresh=local.ConfirmLink(local.PreviewLink("l","中文/云账",modern:true,opening:new("manual",8,3)).PreviewId,"yes");
        var sync=new SyncCoordinator(local,folder);
        await sync.RunAsync();
        local.Fund("old","l",75,5,null,null);
        await sync.RunAsync();
        check(local.SupplierBook(fresh.WalletId) is {Totals:{Credit.Value:8,Spend.Value:3},Days.Length:0} &&
            Directory.GetFiles(Path.Combine(folder.Folder,"wallets-v6"),"开账_中文云账_*.json").Length==1,
            "new baseline excludes old ledger, old edits and private history on real folder transport");
        var walletView=Ledger.Pack(local.WalletPage("l",default));
        check(walletView.Contains("\"localTotals\":{\"credit\":375,\"spend\":200") &&
            local.WalletOf("l").Balance==80,"local history edits retain balances and remain separate from the new baseline");
        var opts=local.Identity!.Settings;
        local.ChangeSync(opts with {DailyUsage=true});
        Usage(local,"l","for-index");
        await sync.RunAsync();
        var index=Directory.GetFiles(Path.Combine(folder.Folder,"index"),"*.tsv").Single();
        check(File.ReadAllText(index).Contains("用量报表") && File.ReadAllLines(index).Skip(1).All(row=>
            File.Exists(Path.Combine(folder.Folder,row.Split('\t')[4]))),"export catalogue points to actual manifest and report files");
        clock.Step(2);
        using var c=Device("C");
        var cLink=c.ConfirmLink(c.PreviewLink("C","C",modern:true,opening:new("zero")).PreviewId,"c");
        var cs=new SyncCoordinator(c,store);
        await cs.RunAsync();clock.Step(1);
        c.Fund("fund","C",20,0,null,null);
        Usage(c,"C","new");
        store.After=path=>{if(path.Contains("充值_"))throw new IOException("lost");};
        var failed=await cs.RunAsync();
        store.After=null;
        check(failed.Issue!=null && c.SupplierBook(cLink.WalletId)!.Totals.Spend.Value==5,"lost credit ack does not block spend");
        c.DisableSync("C",cLink.WalletId);
        await cs.RunAsync(pullOnly:true);
        c.ConfirmLink(c.PreviewLink("C","C",cLink.WalletId).PreviewId,"again");
        var before=store.Writes;
        await cs.RunAsync();
        check(store.Writes==before && c.SupplierBook(cLink.WalletId)!.Totals.Credit.Value==20,"unlink and relink after lost ack does not post twice");
    }
}
