using Deck;
using static Deck.SyncValidation;

static partial class SyncChecks
{
    static async Task PeerRecovery(string root,Action<bool,string> check)
    {
        var time=new ManualClock();time.Set("2026-12-26T12:00:00+08:00");
        var space=Ledger.Id();
        var store=new MemorySyncStore();
        using var source=new Ledger(Scenario.Folder(root,"peer-primary"),time);
        source.ConnectSync(space,new("office"));
        source.Create(new("a","office","USD"),20);
        source.Fund("one","a",1,0,null,null);
        var link=source.ConfirmLink(source.PreviewLink("a","Office").PreviewId,"link");
        var publisher=new SyncCoordinator(source,store);
        await publisher.RunAsync();
        using var target=new Ledger(Scenario.Folder(root,"peer-recovery"),time);
        target.ConnectSync(space,new("home"));
        target.Create(new("b","home","USD"));
        var reader=new SyncCoordinator(target,store);
        await reader.RunAsync(pullOnly:true);
        target.ConfirmLink(target.PreviewLink("b","Home",link.WalletId).PreviewId,"home");
        await reader.RunAsync();
        source.Fund("two","a",2,0,null,null);
        await publisher.RunAsync();
        var origin=source.Identity!;
        var latest=source.LastHead(origin,origin.Device,origin.Lineage)!;
        var file=latest.Files.Single();
        store.Files.TryRemove(file.Path,out var part);
        var peer=latest with {Device="ffffffffffffffffffffffffffffffff",Lineage=Ledger.Id(),Alias="移动设备",
            Sequence=1,Parent=null,CommitId=Ledger.Id(),Files=[],Wallets=[]};
        store.Files[ManifestPath(peer)]=SyncFormat.Encode(peer);
        try{await reader.RunAsync();throw new Exception("accepted missing part");}catch(FileNotFoundException){ }
        check(target.DeviceView("b").Balance==21 && target.SyncStatus().Devices.Length==2,
            "an unavailable monthly part retains that ledger's previous view without blocking a different publisher");
        store.Files[file.Path]=part!;
        await reader.RunAsync();
        check(target.DeviceView("b").Balance==23,"missing part repair applies once without replaying the prior day");
        var next=latest with {Sequence=latest.Sequence+1,Parent=latest.CommitId,CommitId=Ledger.Id()};
        async Task InvalidIndex(PartRef[] files,string reason)
        {
            store.Files[ManifestPath(next)]=SyncFormat.Encode(next with {Files=files});
            try{await reader.RunAsync();throw new Exception("accepted "+reason);}
            catch(InvalidDataException)
            {
                check(target.DeviceView("b").Balance==23 &&
                    target.LastHead(target.Identity!,origin.Device,origin.Lineage)?.CommitId==latest.CommitId,reason);
            }
        }
        await InvalidIndex([],"a shared wallet cannot silently omit a previously published month");
        await InvalidIndex([file with {Revision=file.Revision+1}],"a reused immutable path cannot change its declared revision");
        await InvalidIndex([file with {Bytes=file.Bytes+1}],"a reused immutable path cannot change its declared size");
        store.Files[ManifestPath(next)]=SyncFormat.Encode(next);
        var reads=store.Reads;
        await reader.RunAsync();
        check(store.Reads==reads+1 && target.DeviceView("b").Balance==23,"a repaired header reuses the validated cached month");
    }
}
