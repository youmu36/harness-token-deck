using Deck;
using Deck.Sources;
using static System.IO.Path;

static class TrayChecks
{
    public static void Run(string root,ManualClock time,Action<bool,string> check)
    {
        time.Set("2026-12-17T11:30:00+08:00");
        var path=Combine(root,"tray");
        var backup=Combine(root,"tray.deck");
        using(var db=new Ledger(path,time))
        {
            const string source="Claude Code";
            db.Configure(source,Directory.CreateDirectory(Combine(root,"tray-input")).FullName,true,false,true);
            db.Model("m","待分组",new("USD",1000,new(1,0,0,1)));
            var versions=new Dictionary<string,string>();
            foreach(string id in new[]{"A","B","C","D","local"})
            {
                db.Create(new(id,id,"USD"),20);
                versions[id]=db.Publish(id,"g",1,["m"]).Id;
                if(id=="local")continue;
                var binding=db.Bind(id,"sub2api","https://test.invalid",null);
                db.Observe(binding,new(db.Now,9.999m));
            }
            int seq=0;
            void Add(string provider,int lag=0,bool history=false)
            {
                time.Step(1);
                db.Switch(source,versions[provider]);
                time.Step(1);
                var item=new Usage("request"+(++seq),provider,"m",db.Now-lag,new(500,0,0,500));
                db.Commit(db.Get(source),"sample",new(new(),[item],false,0),history,history?versions[provider]:null);
            }
            string Names()=>string.Join("",db.ActiveBalances().Select(x=>x.Split(' ')[0]));
            Add("local");Add("B",60000,true);
            check(Names()=="","tray excludes local-only, never-active and backfill accounts");
            Add("A");Add("B");Add("C");Add("A");
            check(Names()=="ABC"&&db.ActiveBalances()[0]=="A · 远程 9.99 USD","tray stable slots, deduplication and truncation");
            var filter=new Filter(Analysis:true,IncludeToday:true);
            var start=DateTimeOffset.Parse("2026-12-11T00:00:00+08:00").ToUnixTimeMilliseconds();
            db.Reconcile("A",start,db.Now,8,true);
            db.Reconcile("B",start,db.Now,7,true);
            db.Summarize();var charges=db.ActualCharges(filter);
            check(charges.Count==1 && charges["A"].Amount==8 && charges["A"]==db.PublishedStats(filter).Actual["A"],
                "balance-only update matches analysis, excludes mixed history");
            check(db.ActualCharges(filter with {Model="m"}).Count==0 && db.ActualCharges(filter with {Provider="C"}).Count==0,
                "filtered actuals never include whole account charges");
            Add("D");
            check(Names()=="ADC","fourth active account replaces least recent in place");
            time.Step(480);
            check(db.ActualCharges(filter).Count==0,"actual charge expires after last covered minute");
            check(Names()=="ADC","silent accounts retained without opening tray");
            var old=db.Remote("C")!;
            db.Observe(old,new(db.Now,8.876m));
            check(db.ActiveBalances()[2]=="C · 远程 8.87 USD","retained tray uses latest observed amount");
            db.RemoteState(old,"同步失败",true);
            check(db.ActiveBalances()[2]=="C · 本地回退 19.00 USD","tray and ledger share remote failure policy");
            Add("B");
            check(Names()=="ADB","oldest idle replaced first");
            db.Unbind("A");db.ChangeState("D",null,"archived");
            check(Names()=="B","unbind and archive clear slots");
            db.Bind("B","sub2api","https://test.invalid",null);
            check(db.ActiveBalances().Single().Contains("本地估算"),"rebind does not borrow previous reading");
            db.Run("DELETE FROM config WHERE k='tray-slots'");
            db.InitializeTray();
            check(Names()=="B","upgraded ledger seeds only active bindings");
            db.Backup(backup);
            time.Step(86400*10);db.Scan();db.Compact();
            check(Names()=="B"&&db.SettlementRevision>0,"slots survive settlement and detail expiry");
        }
        using(var db=new Ledger(path,time))
        {
            db.InitializeTray();
            check(db.ActiveBalances().Single().StartsWith("B · "),"tray survives restart");
        }
        var restored=Combine(root,"tray-restored");
        Ledger.Restore(backup,restored);
        using var copy=new Ledger(restored,time);
        check(copy.One("SELECT 1 FROM config WHERE k='tray-slots'")==null && copy.ActiveBalances().Length==0,
            "restored copy carries no binding slots");
    }
}
