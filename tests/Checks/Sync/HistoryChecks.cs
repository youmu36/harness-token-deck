using Deck;
using System.Diagnostics;
using System.Globalization;

static partial class SyncChecks
{
    static async Task History(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        var space=Ledger.Id();
        var storage=new MemorySyncStore();
        var time=new ManualClock();
        time.Set("2022-01-01T12:00:00+08:00");
        using var a=new Ledger(Scenario.Folder(root,"years-a"),time);
        a.Create(new("a","私有","USD"),10);
        a.Configure("Codex",Scenario.Folder(root,"year-input"),true,false,true);
        a.Model("model","待分组",new("USD",1000,new(1,1,1,1)));
        a.Switch("Codex",a.Publish("a","g",1,["model"]).Id);
        const int months=60;
        for(int index=0;index<months;index++)
        {
            var day=new DateOnly(2022,1,1).AddMonths(index);
            time.Set(day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+"T12:01:00+08:00");
            a.Fund("income"+index,"a",1,0,null,null);
            a.Live("Codex",new("year-"+index,"s"+index,"model",a.Now,new(10,0,0,0)));
        }
        a.Summarize();
        a.ConnectSync(space,new("office"));
        var p=a.PreviewLink("a","A");
        check(p.Days==months && p.First=="2022-01-01" && p.Last=="2026-12-01","first preview includes the full authorized historical range");
        var link=a.ConfirmLink(p.PreviewId,"a");
        check(!a.ReadyForPeriodicSync(),"active branch postpones periodic sync");
        try{await new SyncCoordinator(a,storage,periodic:true).RunAsync();throw new Exception("active upload");}
        catch(SyncDeferredException){check(storage.Writes==0 && a.HasSyncPending,"defer keeps pending changes");}
        time.Step(480);
        check(!a.ReadyForPeriodicSync(),"quiet branches still need settlement");
        a.Scan();
        check(a.ReadyForPeriodicSync(),"settled branch releases periodic sync");
        var publisher=new SyncCoordinator(a,storage);
        var before=GC.GetTotalAllocatedBytes();
        var timer=Stopwatch.StartNew();
        var upload=await publisher.RunAsync();
        var bytes=storage.Files.Values.Sum(b=>b.Length);
        Console.WriteLine($"60 months: {timer.ElapsedMilliseconds} ms, {bytes} bytes persisted, {GC.GetTotalAllocatedBytes()-before} bytes allocated");
        check(upload.Uploaded==months+1,"five years have 60 reusable month objects and one commit");
        var path=Scenario.Folder(root,"years-b");
        string? first=null;
        int read=0;
        using(var b=new Ledger(path,time))
        {
            b.Create(new("b","本地","USD"));
            b.ConnectSync(space,new("home"));
            var downloader=new SyncCoordinator(b,storage);
            var discovery=await downloader.RunAsync(pullOnly:true);
            check(discovery.Uploaded==0 && storage.Reads==1 && b.PendingSync().Length==0,
                "a new connection only reads the wallet index, no unpublished days");
            b.ConfirmLink(b.PreviewLink("b","B",link.WalletId).PreviewId,"b");
            storage.BeforeRead=key=>
            {
                first??=key;
                if(++read==5)throw new IOException("offline");
            };
            try{await downloader.RunAsync();throw new Exception("expected download interruption");}catch(IOException){ }
            check(b.DeviceView("b").Tokens==0 && (long)b.One("SELECT count(DISTINCT path) FROM sync_inbox")! ==4,
                "interrupted download stages four complete parts without changing the visible view");
        }
        storage.BeforeRead=key=>{if(key==first)throw new Exception("downloaded the first part again");read++;};
        using var resumed=new Ledger(path,time);
        var reader=new SyncCoordinator(resumed,storage);
        var pulled=await reader.RunAsync(pullOnly:true);
        storage.BeforeRead=null;
        check(read==months+1 && pulled.Uploaded==0 && resumed.HasSyncPending &&
            resumed.DeviceView("b") is {Tokens:600,Balance:69.4m} && resumed.One("SELECT 1 FROM sync_inbox")==null,
            "restart reuses four verified parts and swaps one complete peer snapshot");
        check(resumed.DeviceView("b",first:"2024-01-01",last:"2024-12-31") is {Tokens:120,Credit:12,TotalSpent:null,Balance:null},
            "date filter preserves monthly contributions without a fictitious opening balance");
        await reader.RunAsync();
        var writes=storage.Writes;var reads=storage.Reads;
        await publisher.RunAsync();
        reads=storage.Reads;
        var scope=a.Identity!.Scope;
        check(Ledger.Unpack<SyncSettings>("""{"alias":"old","periodic":true}""") is {Periodic:true,IntervalHours:8},"old periodic value uses eight hours");
        reject(()=>a.ChangeSync(a.Identity.Settings with {IntervalHours=6}),"only supported intervals are accepted");
        foreach(var hours in new[]{4,8,24})
        {
            a.ChangeSync(a.Identity.Settings with {Remind=true,Periodic=true,Startup=true,IntervalHours=hours});
            check(a.Identity.Settings.IntervalHours==hours,"periodic interval preserved");
        }
        check(!a.HasSyncPending && a.Identity.Scope==scope,"local scheduling preferences create no upload or privacy-scope revision");
        var idle=await publisher.RunAsync();
        check(idle.Uploaded==0 && storage.Writes==writes && storage.Reads==reads,"no payload transfer while the five-year ledger is idle");
        a.Fund("last","a",.000001m,0,null,null);
        check((await publisher.RunAsync()).Uploaded==2,"one correction writes exactly one monthly part and one immutable commit");
        await reader.RunAsync();
        check(resumed.DeviceView("b").Balance==69.400001m,"one-day correction preserves all other months");
        a.ChangeSync(a.Identity!.Settings with {Models=true});
        await publisher.RunAsync();await reader.RunAsync();
        check(resumed.One("SELECT data FROM sync_peer_day WHERE stream='usage' LIMIT 1") is string data && data.Contains("model\":\"model"),
            "enabling model names advances projection revisions even when no source data changed");
        a.ChangeSync(a.Identity!.Settings with {Models=false});
        await publisher.RunAsync();await reader.RunAsync();
        check(resumed.One("SELECT 1 FROM sync_peer_day WHERE data LIKE '%\"model\":\"model\"%' LIMIT 1")==null,
            "disabling model names replaces all current model dimensions");
        var stale=a.Identity!;
        a.DisconnectSync();a.ConnectSync(space,new("reconnected"));
        try{await new SyncCoordinator(a,storage,stale).RunAsync();throw new Exception("stale transfer");}
        catch(InvalidDataException){check(a.SyncLinks().Length==0 && a.Identity!.Scope>stale.Scope,"reconnect refuses in-flight work from the old scope");}
    }
}
