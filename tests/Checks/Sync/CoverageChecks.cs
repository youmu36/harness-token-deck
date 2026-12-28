using Deck;
using static WalletCases;

static partial class SyncChecks
{
    static void Coverage(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        var clock=new ManualClock();
        clock.Set("2026-12-21T12:00:00+08:00");
        using var db=new Ledger(Scenario.Folder(root,"sync-coverage"),clock);
        db.Create(new("site","site","USD"));
        db.Upgrade("site",100,0);
        db.Configure("Codex",Scenario.Folder(root,"sync-coverage-logs"),true,false,true);
        db.Model("m","待分组",new("USD",1000,new(1,1,1,1)));
        db.Switch("Codex",db.Publish("site","g",1,["m"]).Id);
        db.ConnectSync(Ledger.Id(),new("office"));
        var link=db.ConfirmLink(db.PreviewLink("site","共享").PreviewId,"share");
        clock.Set("2026-12-22T12:00:00+08:00");
        var noon=db.Now;
        db.Live("Codex",new("one","s","m",noon,new(1000,0,0,0)));
        clock.Step(86400);
        db.Reconcile("site",noon-43200000,noon+43200000,1.5m,true);
        db.Summarize(complete:false);
        check(db.DeviceView("site") is {Actual:1.5m,Estimate:1,Difference:null,PartialDays:1},
            "an interim usage day cannot create an exact difference alongside a closed charge");
        db.Summarize();
        check(db.DeviceView("site") is {Actual:1.5m,Estimate:1,Difference:.5m,PartialDays:0},
            "a complete charge can be compared when the same usage day is final");
        check(db.DeviceView("site") is {CreditPending:true,SpendPending:true},
            "a skipped history is visibly pending even though its numerical starting value is zero");
        var part=db.ExportMonth(link.WalletId,"2026-12");
        var money=part.Days.Single(d=>d.Stream=="remoteDay");
        var state=db.ExportWallet(link);
        var owner=db.Identity!;
        var header=new SyncManifest(SyncFormat.Schema,owner.Space,owner.Device,owner.Lineage,1,Ledger.Id(),null,db.Now,"A",[],[state]);
        var file=new PartRef("example",1,money.Revision,link.WalletId,part.Month);
        void Validate(CloudDay d)=>SyncValidation.Part(part with {Days=[d]},header,file);
        Validate(money);
        reject(()=>Validate(money with {Through=noon}),"full-day charge cannot be declared through noon");
        reject(()=>Validate(money with {Through=noon,Money=money.Money! with {Complete=false,IncomeComplete=true}}),
            "income coverage cannot stop halfway through a day");
        reject(()=>Validate(money with {Money=money.Money! with {Pending=1,Spent=1}}),
            "a remote day cannot carry local debits");
        clock.Step(1);
        db.Live("Codex",new("two","s","m",db.Now,new(1000,0,0,0)));
        db.Summarize();
        check(db.DeviceView("site") is {Difference:null,PartialDays:1},"usage without corresponding remote coverage remains partial");
        clock.Step(60);
        db.Save(db.Settings with {Offset=0});
        clock.Step(60);
        db.Save(db.Settings with {Offset=480});
        clock.Step(86400);
        db.Reconcile("site",noon+43200000,noon+129600000,2,true);
        db.Summarize();
        var next=db.ExportMonth(link.WalletId,"2026-12");
        check(next.Days.Single(d=>d.Day=="2026-12-23" && d.Stream=="remoteDay").Money?.Complete==false &&
            db.DeviceView("site") is {PartialDays:1,Difference:null},
            "temporarily switching the accounting offset prevents a false whole-day comparison");
    }
}
