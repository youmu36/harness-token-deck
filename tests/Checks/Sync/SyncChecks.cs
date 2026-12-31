using Deck;
using static WalletCases;

static partial class SyncChecks
{
    public static async Task Run(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        await SplitBookChecks.Run(root,check);
        await BookChecks.Run(root,check);
        Projection(root,check,reject);
        Coverage(root,check,reject);
        Merge(check,reject);
        ValidatePayloads(check,reject);
        await RestrictedDates(root,check);
        await ReconcileScopes(root,check);
        await ForkedHistory(root,check);
        await PeerRecovery(root,check);
        await Exchange(root,check,reject);
        await CloudBackup(root,check,reject);
        await IndependentUsage(root,check,reject);
        await PeerReports(root,check,reject);
        await TwoExistingLedgers(root,check);
        await CodexTimingChecks.RepublishedTiming(root,check);
        ReportSizes(check);
        UpgradeBackups(root,check);
        await History(root,check,reject);
        await RemoteExchange(root,check,reject);
        await ExistingRemoteWallets(root,check,reject);
        await OpeningBoundary(root,check,reject);
        await OneDriveRoundTrip.Isolated(root,check);
        await GraphChecks.Run(check);
    }

    static void Projection(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        var clock=new ManualClock();clock.Set("2026-12-25T12:00:00+08:00");
        var path=Scenario.Folder(root,"sync-projection");
        var space=Ledger.Id();
        var backup=Path.Combine(root,"sync-copy.deck");
        string device,lineage;
        using(var db=new Ledger(path,clock))
        {
            db.Configure("Codex",Scenario.Folder(root,"sync-input"),true,false,true);
            db.Create(new("private-provider","private-name","USD"),100);
            db.Create(new("denied","private-off","USD"),20);
            db.Model("private-model","待分组",new("USD",1_000_000,new(1,1,1,1)));
            void Add(string id,long input)
            {
                if(id!="")db.Switch("Codex",db.Publish(id,"private-group",1,["private-model"]).Id);
                else db.Switch("Codex",null);
                clock.Step(1);
                db.Live("Codex",new("private-"+id,"private-session-"+id,"private-model",db.Now,new(input,0,0,0)),"private-path");
            }
            Add("private-provider",1);Add("denied",555);Add("",999);
            db.Summarize();
            check(db.Identity==null && db.PendingSync().Length==0,"S1 all sharing is off by default");
            db.ConnectSync(space,new("办公室"));
            device=db.Identity!.Device;lineage=db.Identity.Lineage;
            var preview=db.PreviewLink("private-provider","钱包甲");
            var link=db.ConfirmLink(preview.PreviewId,"link");
            var month=db.ExportMonth(link.WalletId,"2026-12");
            var bytes=SyncFormat.Encode(month);
            var json=System.Text.Encoding.UTF8.GetString(bytes);
            var round=SyncFormat.Decode<MonthPart>(bytes);
            var entry=round.Days.Single(x=>x.Stream=="usage").Rows.Single();
            check(entry.Input==1 && entry.Cost["USD"]==.000001m && entry.Model=="" && !json.Contains("private-") &&
                !json.Contains("denied") && json.Contains("\"requests\": \"1\"") && json.Contains("\n  \"days\": ["),"S1 exact decimal and string counters, no unlinked usage or identifiers");
            check(round.Days.Single(x=>x.Stream=="localDay").Money is {Spent:.000001m,Pending:.000001m},
                "S1 active local debits and pending portion exported by occurrence day");
            reject(()=>db.ExportMonth("unassigned","2026-12"),"unassigned usage requires independent opt-in");
            db.ChangeSync(new("办公室",Models:true,Unassigned:true));
            check(db.ExportMonth("unassigned","2026-12").Days.Single().Rows.Single().Input==999 &&
                db.ExportMonth(link.WalletId,"2026-12").Days.Single(d=>d.Stream=="usage").Rows.Single().Model=="private-model",
                "S1 explicit model and unassigned permissions are independent");
            var dirty=db.PendingSync().Max(x=>x.Revision);
            db.Correct("private-provider","历史充值",0,13,false,99.999999m,true,null);
            check(db.PendingSync().Any(x=>x.Month=="state" && x.Revision>dirty),"wallet-only metadata advances independently of publication");
            db.DisableSync(link.Provider,link.WalletId);
            reject(()=>db.ExportMonth(link.WalletId,"2026-12"),"disabled wallet immediately stops exporting");
            db.Backup(backup);
        }
        using(var reopened=new Ledger(path,clock))
            check(reopened.Identity is {} current && current.Lineage==lineage && current.Device==device &&
                reopened.SyncLinks().Length==0,"S1 local installation and lineage survive restart");
        var restored=Path.Combine(root,"sync-restored");
        Ledger.Restore(backup,restored);
        using(var copy=new Ledger(restored,clock))
        {
            check(copy.Identity==null && copy.PendingSync().Length==0 && copy.SyncLinks().Length==0,"restore disabled with no cached publications");
            copy.ConnectSync(space,new("独立恢复",Unassigned:true));
            check(copy.PendingSync().Any(d=>d.WalletId=="unassigned" && d.Month=="2026-12") &&
                copy.ExportMonth("unassigned","2026-12").Days.Single().Rows.Single().Input==999,
                "explicit unassigned access on connection stages existing usage in the correct space");
            check(copy.Identity!.Device!=device && copy.Identity.Lineage!=lineage,"restored ledger never borrows old generation");
        }
    }
}
