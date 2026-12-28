using Deck;
using static WalletCases;

static partial class SyncChecks
{
    static async Task Faults(string root,ManualClock time,Action<bool,string> check)
    {
        var (input,expected)=Case("S06");
        var folder=Scenario.Folder(root,"interruption");
        var db=new Ledger(folder,time);
        var store=new MemorySyncStore();
        var space=Ledger.Id();
        db.Create(new("p","P","USD"),100);
        db.ConnectSync(space,new("办公室"));
        var link=db.ConfirmLink(db.PreviewLink("p","P").PreviewId,"bind");
        var publisher=new SyncCoordinator(db,store);
        for(int i=0;i<input.Money("visibleSequence");i++)
        {
            db.Fund("fund"+i,"p",1,0,null,null);
            await publisher.RunAsync();
        }
        using var remote=new Ledger(Scenario.Folder(root,"waiting"),time);
        remote.ConnectSync(space,new("家用"));
        remote.Create(new("q","test","USD"));
        var reader=new SyncCoordinator(remote,store);
        await reader.RunAsync();
        remote.ConfirmLink(remote.PreviewLink("q","copy",link.WalletId).PreviewId,"link");
        await reader.RunAsync();
        db.Fund("final","p",1,0,null,null);
        store.Before=path=>
        {
            if(path.StartsWith("commits/"))throw new IOException("afterPartBeforeManifest");
        };
        try{await publisher.RunAsync();throw new Exception("missed first failure");}catch(IOException){ }
        var frozen=db.Outbox(db.Identity!)!;
        var visible=remote.LastHead(remote.Identity!,db.Identity!.Device,db.Identity.Lineage);
        await reader.RunAsync();
        check(visible?.Sequence==expected.Money("visibleAfterFirstFault") && remote.DeviceView("q").Credit==7 &&
            frozen.Manifest.Sequence==input.Money("uploadSequence"),"S06 uploaded part without commit stays invisible");
        var fixedId=frozen.Manifest.CommitId;
        db.Dispose();
        using var restarted=new Ledger(folder,time);
        publisher=new(restarted,store);
        store.Before=null;
        store.After=path=>
        {
            if(!path.StartsWith("commits/"))return;
            restarted.Fund("during","p",1,0,null,null);
            throw new IOException("afterManifestBeforeAck");
        };
        try{await publisher.RunAsync();throw new Exception("missed second failure");}catch(IOException){ }
        var dirty=restarted.PendingSync().Max(x=>x.Revision);
        store.After=null;
        var ack=SyncValidation.ManifestPath(frozen.Manifest);
        var saved=store.Files[ack];
        store.Files[ack]=SyncFormat.Encode(frozen.Manifest with {Alias="other"});
        store.Before=_=>throw new Exception("retry should not upload a commit that is already visible");
        try{await publisher.RunAsync();throw new Exception("accepted duplicate with different values");}
        catch(InvalidDataException){check(restarted.Outbox(restarted.Identity!)!=null,"a differing same-name manifest never confirms a frozen commit");}
        var legacy=new System.Text.Json.JsonSerializerOptions(SyncFormat.Json){WriteIndented=false,Encoder=null};
        store.Files[ack]=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(frozen.Manifest,legacy);
        check(!saved.SequenceEqual(store.Files[ack]) && System.Text.Encoding.UTF8.GetString(saved).Contains("办公室"),
            "new manifests are indented and retain readable Unicode aliases");
        var reads=store.Reads;
        var result=await publisher.RunAsync();
        store.Before=null;
        check(result.Uploaded==0 && store.Reads==reads+1,"retry after a lost acknowledgement reads only the published manifest");
        await reader.RunAsync();
        check(restarted.Identity!.Sequence==expected.Money("visibleAfterRetry") && remote.DeviceView("q").Credit==8 &&
            store.Files.Keys.Count(k=>k.StartsWith("commits/") && k.Contains(fixedId))==expected.Number("publishedCopies") &&
            restarted.PendingSync().Max(x=>x.Revision)==dirty && dirty>frozen.Dirty.Max(x=>x.Revision),
            "S06 lost acknowledgement reuses frozen commit and preserves newer changes");
        await publisher.RunAsync();
        var latest=store.Files.Keys.Single(x=>x.StartsWith("parts/") && x.EndsWith(restarted.Identity.Head+".json"));
        var valid=store.Files[latest];store.Files[latest]=[0];
        try{await reader.RunAsync();throw new Exception("accepted corrupt month");}catch(InvalidDataException){ }
        check(remote.DeviceView("q").Credit==8,"corrupt or incomplete month cannot replace last complete view");
        store.Files[latest]=valid;
        await reader.RunAsync();
        check(remote.DeviceView("q").Credit==9,"replacing damaged part resumes cleanly");
        using var cancel=new CancellationTokenSource();
        restarted.Fund("interrupted","p",1,0,null,null);
        store.After=_=>cancel.Cancel();
        try{await publisher.RunAsync(cancel.Token);throw new Exception("expected cancellation");}catch(OperationCanceledException){ }
        store.After=null;
        restarted.DisableSync("p",link.WalletId,keepBackup:false);
        await publisher.RunAsync();
        check(restarted.PendingSync().Length==0 && restarted.Outbox(restarted.Identity!)==null &&
            restarted.LastHead(restarted.Identity!,restarted.Identity!.Device,restarted.Identity.Lineage)!.Files.Length==0,
            "disabling a wallet drops unpublished outbox and withdraws its references without deleting cloud history");
    }
}
