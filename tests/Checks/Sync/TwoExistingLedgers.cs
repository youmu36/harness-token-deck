using Deck;

static partial class SyncChecks
{
    // Each device has real published history before pairing. Exercise the folder transport
    // with independent local databases, no shared wallet and no pricing import.
    static async Task TwoExistingLedgers(string root,Action<bool,string> check)
    {
        var time=new ManualClock();
        time.Set("2026-11-30T12:00:00+08:00");
        var folder=Scenario.Folder(root,"report-drive");
        var left=new OneDriveFolder(folder,"test");
        var right=new OneDriveFolder(folder,"test");
        var aPath=Scenario.Folder(root,"existing-a");
        var bPath=Scenario.Folder(root,"existing-b");
        using var a=new Ledger(aPath,time);
        using var b=new Ledger(bPath,time);
        void Seed(Ledger db,string name,int tokens)
        {
            db.Configure("Codex",Scenario.Folder(root,name+"-existing-input"),true,false,true);
            db.Model("shared-model","待分组",new("USD",1000,new(1,1,1,1)));
            db.Create(new("local",name,"USD"),100);
            db.Switch("Codex",db.Publish("local","基础组",1,["shared-model"]).Id);
            time.Step(1);
            db.Live("Codex",new(name+"-priced",name,"shared-model",db.Now,new(tokens-100,0,0,100),2000));
        }
        void Unassigned(Ledger db,string key,int tokens)
        {
            db.Switch("Codex",null);
            time.Step(1);
            db.Live("Codex",new(key,key,"shared-model",db.Now,new(tokens,0,0,0)));
            db.Summarize();
        }
        Seed(a,"A",1000);
        Seed(b,"B",2000);
        time.Set("2026-12-01T12:00:00+08:00");
        Unassigned(a,"A-extra",100);
        Unassigned(b,"B-extra",200);
        time.Set("2026-12-02T12:00:00+08:00");
        a.Summarize();b.Summarize();
        var local=new Filter(IncludeToday:true);
        check(a.Stats(local).Total.Total==1100 && b.Stats(local).Total.Total==2200 &&
            a.Identity==null && b.Identity==null,"both devices start with distinct assigned and unassigned usage before pairing");

        await left.Open(null,default);
        await right.Open(left.Space,default);
        var space=left.Space;
        a.ConnectSync(space,new("A",Transport:"folder"));
        b.ConnectSync(space,new("B",Transport:"folder"));
        var first=new SyncCoordinator(a,left);
        var second=new SyncCoordinator(b,right);
        var x=await first.RunAsync(pullOnly:true);
        var y=await second.RunAsync(pullOnly:true);
        check(x.Uploaded==0 && y.Uploaded==0 && a.SyncLinks().Length==0 && b.SyncLinks().Length==0,
            "first connection uploads neither pre-existing ledger");
        Filter Peer(SyncIdentity id)=>local with {Space=space,Device=id.Device,Lineage=id.Lineage};
        var fromA=Peer(a.Identity!);
        var fromB=Peer(b.Identity!);
        var all=local with {Space=space,Device="all"};
        foreach(var db in new[]{a,b})
            db.ChangeSync(db.Identity!.Settings with {DailyUsage=true,Unassigned=true,Models=true,ReportGroups=true});
        await first.RunAsync();
        await second.RunAsync();
        check(a.Stats(all).Total.Total==1100 && b.Stats(all).Total.Total==3300,
            "pull-before-publish requires A to fetch B after B's first upload");
        await first.RunAsync();
        bool SameView(Ledger db,Filter filter,long total,decimal amount,long requests)=>
            db.Stats(filter).Total is var t && t.Total==total && t.Cost["USD"]==amount && t.Count==requests;
        check(SameView(a,local,1100,1,2) && SameView(b,local,2200,2,2) &&
            SameView(a,fromB,2200,2,2) && SameView(b,fromA,1100,1,2),
            "A and B keep their own data and each sees the other device's exact published usage and cost");
        var firstTotal=a.Stats(all);
        var secondTotal=b.Stats(all);
        check(SameView(a,all,3300,3,4) && SameView(b,all,3300,3,4) && firstTotal.Total.Unknown==2 &&
            secondTotal.Total.Unknown==2 && firstTotal.Periods["2026-11-30"].Total==3000 &&
            firstTotal.Periods["2026-12-01"].Total==300 &&
            firstTotal.Periods.All(p=>secondTotal.Periods[p.Key].Total==p.Value.Total) &&
            a.Details(all with {Revision=firstTotal.Revision}).Rows["shared-model"].Total==3300 &&
            b.Details(all with {Revision=secondTotal.Revision}).Rows["shared-model"].Total==3300,
            "both combined reports agree on monthly boundary, daily bars, model totals, missing prices and USD");
        Unassigned(a,"A-later",30);
        Unassigned(b,"B-later",70);
        await second.RunAsync();await first.RunAsync();await second.RunAsync();
        check(SameView(a,local,1130,1,3) && SameView(b,local,2270,2,3) &&
            SameView(a,fromB,2270,2,3) && SameView(b,fromA,1130,1,3) &&
            SameView(a,all,3400,3,6) && SameView(b,all,3400,3,6),
            "two-sided increments converge in reverse order and preserve both originals");
        var idleA=await first.RunAsync();
        var idleB=await second.RunAsync();
        check(idleA is {Uploaded:0,Downloaded:0} && idleB is {Uploaded:0,Downloaded:0} &&
            (long)a.One("SELECT count(*) FROM facts")! ==3 && (long)b.One("SELECT count(*) FROM facts")! ==3 &&
            a.DeviceUsage(new()).Total.Tokens==3400 && b.DeviceUsage(new()).Total.Tokens==3400,
            "repeat sync is idle, peer rows stay out of local facts and both device tables match the charts");
    }
}
