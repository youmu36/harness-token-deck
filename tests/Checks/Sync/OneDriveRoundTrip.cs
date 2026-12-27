using Deck;
using static Deck.Rules;

internal static class OneDriveRoundTrip
{
    internal static async Task Run(string run)
    {
        Require(SyncFormat.ValidId(run));
        var local=Path.GetFullPath(Path.Combine(".verify","onedrive-"+run));
        var personal=Environment.GetEnvironmentVariable("OneDrive")??throw new InvalidDataException("OneDrive directory not set");
        await Exchange(local,personal,run);
    }

    internal static async Task Isolated(string root,Action<bool,string> check)
    {
        var local=Path.Combine(root,"folder-ledgers");
        var folder=Scenario.Folder(root,"isolated-client");
        var run=Ledger.Id();
        await Exchange(local,folder,run);
        var store=new OneDriveFolder(folder,"test",run);
        await store.Open(null,default);
        var before=await store.ReadAsync("space.json",default);
        try{await store.CreateAsync("space.json",[1],default);throw new Exception("overwrote space");}
        catch(SyncCollisionException)
        {
            var after=await store.ReadAsync("space.json",default);
            check(before.SequenceEqual(after),
                "isolated OneDrive folder preserves existing objects and converges at 5000 tokens and 95.000001 USD");
        }
        try{await store.Open(Ledger.Id(),default);throw new Exception("joined wrong space");}
        catch(InvalidDataException){check(true,"a different client space cannot inherit the prior ledger's uploads");}
        var marker=Path.Combine(store.Folder,"space.json");
        check(File.ReadAllText(marker).Contains("\n  \"space\": "),"space marker has an indented structure");
        var conflict=Path.Combine(store.Folder,"space-otherPC.json");
        File.WriteAllBytes(conflict,before);
        try{await store.Open(null,default);throw new Exception("accepted a conflicting marker");}
        catch(InvalidDataException){check(true,"OneDrive conflict copies require explicit review");}
        File.Delete(conflict);
        File.WriteAllBytes(marker,SyncFormat.Encode(new {schema=1,space=Ledger.Id(),environment="test"}));
        try{await store.CreateAsync("commits/blocked.json",before,default);throw new Exception("published into changed space");}
        catch(InvalidDataException){check(!File.Exists(Path.Combine(store.Folder,"commits","blocked.json")),
            "a swapped marker during a transfer prevents publication");}
        var empty=Scenario.Folder(root,"folder-cancelled");
        var target=new OneDriveFolder(empty,"test");
        await target.Open(null,default);
        var time=new ManualClock();time.Set("2026-12-20T12:00:00+08:00");
        using var db=new Ledger(Scenario.Folder(root,"folder-cancelled-db"),time);
        db.Create(new("p","P","USD"));
        db.ConnectSync(target.Space,new("cancelled",Transport:"folder"));
        var link=db.ConfirmLink(db.PreviewLink("p","P").PreviewId,"link");
        db.Fund("fresh","p",5,0,null,null);
        db.FreezeSync(db.Identity!,default);
        db.DisableSync("p",link.WalletId);
        var result=await new SyncCoordinator(db,target).RunAsync();
        check(result.Uploaded==1 && !Directory.Exists(Path.Combine(target.Folder,"parts")),
            "revoking the first frozen transfer before a commit folder exists writes no wallet data");
        var other=new OneDriveFolder(empty,"test",Ledger.Id());
        await other.Open(null,default);
        var files=Directory.GetFiles(other.Folder,"*.json",SearchOption.AllDirectories);
        try{await new SyncCoordinator(db,other).RunAsync();throw new Exception("missing commits");}
        catch(InvalidDataException)
        {
            check(files.SequenceEqual(Directory.GetFiles(other.Folder,"*.json",SearchOption.AllDirectories)),
                "absence of a previously confirmed local lineage prevents new publication");
        }
    }

    static async Task Exchange(string local,string personal,string run)
    {
        var store=new OneDriveFolder(personal,"test",run);
        Require(!Directory.Exists(store.Folder) && !Directory.Exists(local),"Test run must start with a new folder");
        Directory.CreateDirectory(local);
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct=stop.Token;
        await store.Open(null,ct);
        var second=new OneDriveFolder(personal,"test",run);
        await second.Open(store.Space,ct);
        var time=new ManualClock();time.Set("2026-12-20T12:00:00+08:00");
        Ledger Demo(string name,decimal opening)
        {
            var db=new Ledger(Path.Combine(local,name),time);
            db.ConnectSync(store.Space,new(name,Transport:"folder"));
            db.Create(new("example",name,"USD"),opening);
            db.Configure("Codex",Scenario.Folder(local,name+"-input"),true,false,true);
            db.Model("sample","待分组",new("USD",1000,new(1,1,1,1)));
            db.Switch("Codex",db.Publish("example","sample",1,["sample"]).Id);
            time.Step(1);
            db.Live("Codex",new("sample","demo","sample",db.Now,new(name=="demo-a"?3000:2000,0,0,0)));
            return db;
        }
        using var a=Demo("demo-a",100);
        using var b=Demo("demo-b",0);
        var x=new SyncCoordinator(a,store);
        var y=new SyncCoordinator(b,second);
        var first=a.ConfirmLink(a.PreviewLink("example","Demo").PreviewId,"test-a");
        await x.RunAsync(ct);
        await y.RunAsync(ct);
        b.ConfirmLink(b.PreviewLink("example","Demo",first.WalletId).PreviewId,"test-b");
        await y.RunAsync(ct);await x.RunAsync(ct);
        Require(a.DeviceView("example") is {Tokens:5000,Balance:95} && b.DeviceView("example") is {Tokens:5000,Balance:95});
        time.Step(2);b.Fund("test","example",.000001m,0,null,null);
        await y.RunAsync(ct);await x.RunAsync(ct);
        Require(a.DeviceView("example").Balance==95.000001m);
        var unchanged=await y.RunAsync(ct);
        Require(unchanged is {Uploaded:0,Downloaded:0,Pending:0});
        var names=Directory.GetFiles(store.Folder,"*.json",SearchOption.AllDirectories)
            .Select(path=>Path.GetRelativePath(store.Folder,path)).ToArray();
        Require(names.Length==7,"unexpected objects in two-node client round trip");
        File.WriteAllLines(Path.Combine(local,"files.txt"),names);
        Console.WriteLine($"OneDrive client folder {run} · synthetic ledgers, 5000 tokens, balance 95.000001, {names.Length} files, idle 0 writes");
    }
}
