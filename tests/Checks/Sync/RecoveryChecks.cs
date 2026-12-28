using Deck;
using static Deck.SyncValidation;

static partial class SyncChecks
{
    static async Task RestrictedDates(string root,Action<bool,string> check)
    {
        var clock=new ManualClock();clock.Set("2026-12-24T12:00:00+08:00");
        using var db=new Ledger(Scenario.Folder(root,"scope-dates"),clock);
        db.Configure("Codex",Scenario.Folder(root,"scope-input"),true,false,true);
        db.Create(new("p","shared","USD"),100);
        db.Create(new("q","private","USD"),100);
        db.Model("m","待分组",Scenario.Standard);
        var other=db.Publish("q","Q",1,["m"]).Id;
        db.Switch("Codex",other);
        clock.Step(1);
        db.Live("Codex",new("private","private","m",db.Now,new(42,0,0,0)));
        clock.Step(86400);
        db.Switch("Codex",db.Publish("p","P",1,["m"]).Id);
        clock.Step(1);
        db.Live("Codex",new("shared","shared","m",db.Now,new(12,0,0,0)));
        db.Summarize();
        var space=Ledger.Id();
        db.ConnectSync(space,new("office"));
        var wallet=db.ConfirmLink(db.PreviewLink("p","P").PreviewId,"c").WalletId;
        var store=new MemorySyncStore();
        var sync=new SyncCoordinator(db,store);
        await sync.RunAsync();
        var part=db.ExportMonth(wallet,"2026-12");
        check(part.Days.All(x=>x.Day=="2026-12-25") && part.Days.Single(x=>x.Stream=="usage").Rows.Single().Input==12,
            "even an empty usage row must not disclose another wallet's activity date");
        db.DisconnectSync();
        db.ConnectSync(space,new("reconnected"));
        var discovery=await sync.RunAsync(pullOnly:true);
        check(discovery.Uploaded==0 && db.SyncLinks().Length==0 && db.CloudOptions("p").Single().WalletId==wallet,
            "a single publisher can reselect its last confirmed wallet after reconnect without enabling it implicitly");
        var branch=(long)db.One("SELECT branch FROM facts WHERE provider='p'")!;
        db.Confirm(db.Preview(new("Codex",other,[branch])).Id);
        db.Summarize();
        db.ConfirmLink(db.PreviewLink("p","P",wallet).PreviewId,"again");
        await sync.RunAsync();
        var latest=db.LastHead(db.Identity!,db.Identity!.Device,db.Identity.Lineage)!;
        var retracted=SyncFormat.Decode<MonthPart>(store.Files[latest.Files.Single().Path]);
        check(retracted.Days.All(x=>x.Day=="2026-12-25") && retracted.Days.Single(x=>x.Stream=="usage").Deleted,
            "a previously published day removed while disconnected is explicitly withdrawn when relinked");
    }

    static async Task ReconcileScopes(string root,Action<bool,string> check)
    {
        var time=new ManualClock();time.Set("2026-12-26T12:00:00+08:00");
        var space=Ledger.Id();
        var store=new MemorySyncStore();
        var folder=Scenario.Folder(root,"reconcile");
        using(var db=new Ledger(folder,time))
        {
            db.Create(new("p","P","USD"));
            db.ConnectSync(space,new("office"));
            var link=db.ConfirmLink(db.PreviewLink("p","P").PreviewId,"link");
            db.Fund("fund","p",5,0,null,null);
            store.After=path=>{if(path.StartsWith("commits/"))throw new IOException("lost confirmation");};
            try{await new SyncCoordinator(db,store).RunAsync();throw new Exception("missed fault");}catch(IOException){ }
            db.DisableSync("p",link.WalletId,keepBackup:false);
            check(db.Outbox(db.Identity!)==null && db.One("SELECT 1 FROM sync_part")==null,
                "revocation discards private frozen payloads before further network access");
        }
        store.After=null;
        var writes=store.Writes;
        using var reopened=new Ledger(folder,time);
        var sync=new SyncCoordinator(reopened,store);
        var discovery=await sync.RunAsync(pullOnly:true);
        check(discovery.Uploaded==0 && reopened.Identity!.Sequence==1 && reopened.SyncLinks().Length==0,
            "after restart a lost confirmation is reconciled without publishing withdrawn data");
        var result=await sync.RunAsync();
        var owner=reopened.Identity!;
        var last=reopened.LastHead(owner,owner.Device,owner.Lineage)!;
        check(result.Uploaded==1 && store.Writes==writes+1 && last.Sequence==2 && last.Files.Length==0 && last.Wallets.Length==0,
            "next manifest withdraws the old references and never sends the revoked wallet again");
    }

    static async Task ForkedHistory(string root,Action<bool,string> check)
    {
        var time=new ManualClock();time.Set("2026-12-26T12:00:00+08:00");
        using var db=new Ledger(Scenario.Folder(root,"forks"),time);
        var store=new MemorySyncStore{Reverse=true};
        db.ConnectSync(Ledger.Id(),new("office"));
        var sync=new SyncCoordinator(db,store);
        var first=new SyncManifest(1,db.Identity!.Space,Ledger.Id(),Ledger.Id(),1,Ledger.Id(),null,db.Now,"B",[],[]);
        var second=first with {Sequence=2,CommitId=Ledger.Id(),Parent=first.CommitId};
        void Save(SyncManifest m)=>store.Files[ManifestPath(m)]=SyncFormat.Encode(m);
        Save(first);Save(second);
        var fork=first with {CommitId=Ledger.Id()};
        Save(fork);
        async Task Reject(string name)
        {
            try{await sync.RunAsync();throw new Exception("accepted "+name);}
            catch(InvalidDataException){check(db.SyncStatus().Devices.Length==0,name);}
        }
        await Reject("a newer head listed first must not hide an earlier fork on another page");
        store.Files.TryRemove(ManifestPath(fork),out _);
        Save(second with {Parent=Ledger.Id()});
        await Reject("initial discovery verifies the head's parent against the listed predecessor");
        Save(second);
        await sync.RunAsync();
        check(db.SyncStatus().Devices.Length==1,"a repaired lineage can be discovered again");
    }
}
