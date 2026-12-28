using Deck;
using System.Text;

static partial class SyncChecks
{
    static async Task CloudBackup(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        var clock=new ManualClock();
        clock.Set("2026-12-18T12:00:00+08:00");
        var space=Ledger.Id();
        var store=new MemorySyncStore();
        using var a=new Ledger(Scenario.Folder(root,"backup-a"),clock);
        a.Create(new("private-supplier","供应商","USD",Website:"https://private.example"),70,100,30);
        a.Configure("Codex",Scenario.Folder(root,"backup-a-input"),true,false,true);
        a.Category(null,"自定义");
        var quote=new Quote("USD",1000,new(1,1,1,1),Threshold:10000,Above:new(2,2,2,2))
            {Additional=[new(20000,new(3,3,3,3))]};
        a.Model("alpha","自定义",quote);
        var offer=a.Publish("private-supplier","测试价格组",1.25m,["alpha"]);
        a.SetGroupKey(offer.GroupId,new("private-key-file","private-mask"));
        a.Switch("Codex",offer.Id);
        a.Fund("private-order","private-supplier",10,2,72.123456789m,"CNY","private-note");
        clock.Step(1);
        a.Live("Codex",new("private-key","private-session","alpha",a.Now,new(900,450,50,100),2000));
        clock.Step(481);a.Scan();
        a.ConnectSync(space,new("甲",DailyUsage:true,Models:true,Pricing:true));
        var link=a.ConfirmLink(a.PreviewLink("private-supplier","共享账户").PreviewId,"new");
        var first=new SyncCoordinator(a,store);
        await first.RunAsync();
        var json=string.Join("",store.Files.Values.Select(bytes=>Encoding.UTF8.GetString(bytes.AsSpan().StartsWith(ReportCompression.Prefix)?ReportCompression.UnpackPart(bytes):bytes)));
        check(!json.Contains("private-") && !json.Contains("private.example") && json.Contains("测试价格组") &&
            json.Contains("72.123456789") && json.Contains("本地消费"),"backup contains exact postings and no local IDs, credentials, URLs, session labels or notes");

        var folder=Scenario.Folder(root,"backup-b");
        string provider;
        using(var b=new Ledger(folder,clock))
        {
            b.ConnectSync(space,new("乙"));
            var second=new SyncCoordinator(b,store);
            await second.RunAsync(pullOnly:true);
            var r=b.DeviceUsage(new());
            check(r.Rows.Single() is {Day:"2026-12-18",Tokens:1000,HitPercent:50,Tps:50,Written:50} &&
                r.Total.Cost["USD"]==1.25m && b.SyncLinks().Length==0 && b.One("SELECT 1 FROM models")==null &&
                b.One("SELECT 1 FROM providers")==null,"device usage and pricing discovery need no wallet or import");
            check(Ledger.Pack(r).Contains("\"tokens\":\"1000\""),"device count strings survive the desktop bridge");
            var draft=b.PreviewRestore(link.WalletId,"本机供应商");
            check(draft.PastCredit==100 && draft.PastSpent==30 && b.One("SELECT 1 FROM providers")==null,"wallet preview is read only");
            reject(()=>b.ConfirmLink(draft.PreviewId,"restore"),"incomplete download cannot create a partial wallet");
            var restoring=new SyncCoordinator(b,store,restore:b.PendingRestore(draft.PreviewId));
            var missing=store.Files.Keys.Single(k=>k.Contains("/"+link.WalletId+"-"));
            var bytes=store.Files[missing];
            store.Files[missing]=[0];
            try{await restoring.RunAsync(pullOnly:true);throw new Exception("invalid history accepted");}
            catch(InvalidDataException){check(b.One("SELECT 1 FROM providers")==null,"bad wallet part leaves no partial provider");}
            store.Files[missing]=bytes;
            await restoring.RunAsync(pullOnly:true);
            provider=b.ConfirmLink(draft.PreviewId,"restore").Provider;
            check(b.ConfirmLink(draft.PreviewId,"restore").Provider==provider,"retrying a restore does not create another provider");
            await second.RunAsync(pullOnly:true);
            check(b.Snapshot(provider) is {Balance:80.75m,Pending:0,Wallet:{TotalCredit:110,Gift:2,TotalSpent:31.25m}} &&
                b.Wallets().Accounts.Single().Available.Amount==80.75m && b.Wallets().Accounts.Single().Paid["CNY"]==72.123456789m &&
                b.One("SELECT 1 FROM facts")==null,"wallet cards, totals and payments use the restored history without fabricated facts");
            var rows=(Movement[])b.StatementPage(provider,"2026-12-18",false,0).Rows;
            check(rows.Length==2 && rows.Single(m=>m.At==0).Kind=="本地消费（日合计）" && b.Movements(provider).Length==2 && rows.All(m=>m.Origin=="甲") && rows.Single(m=>m.Kind=="入账").Paid==72.123456789m &&
                b.StatementDates(provider,false,false).Single()=="2026-12-18" &&
                b.DiaryMonth(provider,"2026-12",false).Single() is {Income:10,Gift:2,Local:1.25m},
                "imported postings and daily diary appear in the wallet");
            var source=b.PricingSources().Single();
            var plan=b.PreviewPricing(source);
            check(plan.Targets.Single()==provider,"prices map to the linked wallet even if the supplier was renamed");
            b.Model("local","待分组",Scenario.Standard);
            reject(()=>b.ImportPricing(new(plan.Id,["alpha"],[],false)),"stale pricing preview cannot overwrite local changes");
            plan=b.PreviewPricing(source);
            reject(()=>b.ImportPricing(new(plan.Id,["alpha"],[new(0,provider,["invalid"])],false)),"bad group selection aborts the entire import");
            check(b.One("SELECT 1 FROM models WHERE name='alpha'")==null,"failed group import rolls back the model pool");
            b.ImportPricing(new(plan.Id,["alpha"],[new(0,provider,["测试价格组"])],false));
            var imported=b.Version((string)b.One("SELECT id FROM versions")!);
            check(imported.Factor==1.25m && imported.Quotes["alpha"].SameAs(quote) &&
                Ledger.Unpack<Quote>(b.One("SELECT quote FROM models WHERE category='自定义'")).SameAs(quote) &&
                b.One("SELECT 1 FROM config WHERE k LIKE 'group-key:%'")==null && b.Links().Length==0,
                "advanced prices, unscaled pool quote and fixed factor round-trip without automatic bindings");
            b.Configure("Codex",Scenario.Folder(root,"backup-b-input"),true,false,true);
            b.Switch("Codex",imported.Id);
            clock.Step(86400);
            b.Live("Codex",new("b","s","alpha",b.Now,new(1800,0,0,200),8000));
            b.Fund("b-order",provider,3,0,null,null);
            await second.RunAsync();await first.RunAsync();
            check(a.Snapshot("private-supplier") is {Balance:81.25m,Pending:2.5m,Wallet:{TotalCredit:113,TotalSpent:33.75m}} &&
                b.Snapshot(provider).Balance==81.25m,"second computer sends new charges and deposits back to the same wallet");
            check(b.DeviceUsage(new()).Total is {Tokens:3000,Tps:30} && b.DeviceUsage(new(Group:"device")).Count==2 &&
                b.DeviceUsage(new(Model:"alpha",Last:"2026-12-18")).Total.Tokens==1000 &&
                b.DeviceUsage(new(Group:"model")).Rows.Single().Cost["USD"]==3.75m,
                "all-device and wallet projections count once with weighted TPS and device, model, date breakdowns");
            clock.Step(500);b.Scan();
            await second.RunAsync();await first.RunAsync();
            check(a.Snapshot("private-supplier") is {Balance:81.25m,Pending:0} &&
                ((Movement[])a.Statement("private-supplier","2026-12-19",false,0)).Length==2,
                "settlement moves pending charges to posted exactly once");
            a.Fund("private-order","private-supplier",11,2,70,"CNY",expected:0);
            await first.RunAsync();await second.RunAsync();await first.RunAsync();
            check(a.Snapshot("private-supplier").Balance==82.25m && b.Snapshot(provider).Balance==82.25m &&
                b.DiaryMonth(provider,"2026-12",false).Sum(d=>d.Income)==14,"receipt revision replaces a prior day on every device");
            b.Correct(provider,"历史消费",30,35,false,82.25m,true,null);
            await second.RunAsync();await first.RunAsync();
            check(a.Snapshot("private-supplier").Wallet.PastSpent==35 && a.Snapshot("private-supplier").Balance==82.25m,
                "a restored common amount can be edited without duplicating credits or moving cash");
            var priceFiles=store.Files.Count(p=>p.Key.Contains("/pricing-"));
            check(priceFiles==1 && (await second.RunAsync()).Uploaded==0,"ordinary wallet changes reuse pricing snapshot and idle sync writes nothing");
            a.Publish("private-supplier","测试价格组",3,["alpha"]);
            await first.RunAsync();await second.RunAsync();
            var next=b.PreviewPricing(b.PricingSources().Single());
            check(next.Prices.Suppliers.Single().Groups.Single().Factor==3 &&
                b.DeviceUsage(new()).Total.Cost["USD"]==3.75m && b.Version(imported.Id).Factor==1.25m,
                "new upload freezes the new factor without repricing history or silently replacing the receiving group");
            a.DisableSync("private-supplier",link.WalletId);
            a.Fund("never-published","private-supplier",99,0,null,null);
            await first.RunAsync();
            using var third=new Ledger(Scenario.Folder(root,"backup-c"),clock);
            third.ConnectSync(space,new("丙"));
            await new SyncCoordinator(third,store).RunAsync(pullOnly:true);
            var thirdDraft=third.PreviewRestore(link.WalletId,"新设备");
            await new SyncCoordinator(third,store,restore:link.WalletId).RunAsync(pullOnly:true);
            var thirdLink=third.ConfirmLink(thirdDraft.PreviewId,"third");
            check(third.Snapshot(thirdLink.Provider) is {Balance:82.25m,Wallet.PastSpent:35} &&
                third.DiaryMonth(thirdLink.Provider,"2026-12",false).Sum(d=>d.Income)==14,
                "third device restores both writers after one pauses, without its later private receipt");
            b.DisconnectSync();
        }
        using var reopened=new Ledger(folder,clock);
        check(reopened.Identity==null && reopened.Snapshot(provider).Balance==82.25m &&
            reopened.StatementDates(provider,false,false).Length==2,"imported wallet remains usable after disconnect and restart");
    }
}
