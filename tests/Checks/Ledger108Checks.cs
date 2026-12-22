using Deck;
using Deck.Sources;
using static System.IO.Path;

static class Ledger108Checks
{
    public static void Run(string root,ManualClock time,Action<bool,string> check,Action<Action,string> reject)
    {
        const string source="Codex";
        string Lab(string name)=>Directory.CreateDirectory(Combine(root,"108-"+name)).FullName;
        (Edition A,Edition B) Setup(Ledger db)
        {
            db.Configure(source,Lab("logs"),true,false,true);
            db.Create(new("a","A","USD"),20);db.Create(new("b","B","USD"),30);
            db.Model("m","待分组",new("USD",1000,new(1,1,1,1)));
            var a=db.Publish("a","ordinary",1,["m"]);
            var b=db.Publish("b","other",2,["m"]);
            db.ManualGroups(source,[a.GroupId,b.GroupId]);
            return (a,b);
        }
        void Add(Ledger db,string key,string raw,long tokens=1000,long? at=null,long? started=null,string? tag=null)=>
            db.Commit(db.Get(source),"sample",new(new(),[new Usage(key,raw,"m",at??db.Now,new(tokens,0,0,0),Started:started)
                {ProviderTag=tag}],false,0),false,null);
        time.Set("2026-12-15T23:50:00+08:00");
        var path=Lab("routing");
        string first,second;
        Edition a,b;
        using(var db=new Ledger(path,time))
        {
            (a,b)=Setup(db);
            reject(()=>db.ManualGroups(source,[b.GroupId,b.GroupId]),"group selection must be unique");
            time.Step(60);Add(db,"1","one");
            time.Step(60);Add(db,"2","two");
            var sessions=db.ReadMonitor(source,null).Sessions;
            first=sessions.Single(s=>s.Serial==1).Session;second=sessions.Single(s=>s.Serial==2).Session;
            check(db.WalletOf("a").Balance==18 && db.WalletOf("b").Balance==30,"new sessions use first checked group");
            time.Step(1);db.AssignSession(source,second,b.GroupId);
            time.Step(1);Add(db,"3","one");Add(db,"4","two");
            check(db.WalletOf("a").Balance==17 && db.WalletOf("b").Balance==28,"manual parallel suppliers, forward only");
            Add(db,"5","two",at:db.Now-1500);
            check(db.WalletOf("a").Balance==16,"late fact retains pre-assignment version");
            Add(db,"6","two",started:db.Now-1500);
            check(db.WalletOf("b") is {Balance:28,Missing:1},"request straddling session change remains unpriced");
            time.Step(1);db.Publish("b","other",3,["m"]);time.Step(1);Add(db,"7","two");
            check(db.WalletOf("b").Balance==25,"assigned session follows revised group quote");
            time.Step(478);Add(db,"8","two");Add(db,"9","next");
            var report=db.ReadMonitor(source,second);
            check(report.Sessions.Single(s=>s.Session==second) is {Serial:2} &&
                report.Sessions.Single(s=>s.Session!=first&&s.Session!=second).Serial==1,"midnight resets new sessions only");
            time.Step(500);Add(db,"10","two");db.Scan();
            check(db.Branches(source).Count(x=>x.Session==second&&x.Serial==2)==2 &&
                db.Movements("b").Any(m=>m.Note!.Contains("2026-12-15 会话 2 · 分支 1")),"wallet identifies original date, session and branch");
        }
        using(var db=new Ledger(path,time))
        {
            check(db.ReadMonitor(source,null).Sessions.Single(x=>x.Session==second).AssignedGroup==b.GroupId &&
                db.Get(source).ManualGroups!.SequenceEqual([a.GroupId,b.GroupId]),"pin and session assignment survive restart");
            db.ManualGroups(source,[b.GroupId,a.GroupId]);
            time.Step(1);Add(db,"11","fresh");
            check(db.WalletOf("b").Balance==16,"pin controls new session");
            db.ChangeState("b",b.GroupId,"archived");time.Step(1);Add(db,"12","two");
            check(db.Get(source).Version==a.Id && db.WalletOf("a").Balance==14 &&
                db.ReadMonitor(source,null).Sessions.Single(x=>x.Session==second).AssignedGroup==null,"archive removes assignments and promotes next group");
            reject(()=>db.AssignSession(source,first,b.GroupId),"cannot assign unchecked group");
            time.Step(3600);reject(()=>db.AssignSession(source,second,a.GroupId),"expired sessions cannot be reassigned");
        }
        time.Set("2026-12-16T23:59:00+08:00");
        var old=Lab("number");
        using(var db=new Ledger(old,time))
        {
            Setup(db);var start=db.Now;
            time.Step(65);Add(db,"1","after");
            time.Step(2);Add(db,"2","previous",started:start+59500);
            time.Step(1);Add(db,"3","earlier",at:start+64000);
            time.Step(1);Add(db,"4","tie",at:start+64000);
            var report=db.ReadMonitor(source,null).Sessions.OrderBy(x=>x.Started).ThenBy(x=>x.Serial).ToArray();
            check(report.Select(x=>x.Serial).SequenceEqual([1L,1,2,3]) && report[0].Started==start+59500,
                "late first request, tied starts and start before midnight");
            var binding=db.Bind("a","sub2api","https://example.invalid",null);
            db.Observe(binding,new(db.Now,20));time.Step(2);db.Observe(binding,new(db.Now,25));
            db.Run("""
                DROP TABLE remote_days; DROP TABLE branch_archive; DROP TABLE receipt_sources; DROP TABLE session_numbers; DROP TABLE manual_routes;
                CREATE TABLE session_slots(session TEXT PRIMARY KEY,slot INTEGER NOT NULL) WITHOUT ROWID;
                INSERT INTO session_slots SELECT DISTINCT session,1 FROM branches;
                PRAGMA user_version=107;
                """);
        }
        using(var db=new Ledger(old,time))
        {
            check(db.ReadMonitor(source,null).Sessions.OrderBy(x=>x.Started).ThenBy(x=>x.Serial).Select(x=>x.Serial).SequenceEqual([1L,1,2,3]) &&
                Directory.GetFiles(old,"before-107-*.sqlite").Length==1 && db.Diary("a",0,default,true).Single().Income==5 &&
                db.WalletOf("a").Balance==21,"107 migration rebuilds daily numbers and remote day index without recharging");
        }
        time.Set("2026-12-16T12:00:00+08:00");
        using(var db=new Ledger(Lab("automatic"),time))
        {
            (a,b)=Setup(db);
            db.Link("a",a.Group,"red");db.Link("b",b.Group,"blue");
            db.IdentifyProvider=(_,tag)=>new(tag=="red"?a.GroupId:b.GroupId,0);
            db.Automatic(source,true);
            time.Step(1);Add(db,"1","one",tag:"blue");
            time.Step(1);Add(db,"2","two",tag:"red");
            time.Step(1);Add(db,"3","one",tag:"blue");
            var sessions=db.ReadMonitor(source,null).Sessions;
            check(sessions.OrderBy(s=>s.Started).Select(s=>s.GroupId).SequenceEqual([b.GroupId,a.GroupId]) &&
                db.WalletOf("b").Spent==4 && db.WalletOf("a").Spent==1,"parallel automatic sessions retain independent verified suppliers");
            reject(()=>db.ManualGroups(source,[b.GroupId]),"manual controls unavailable during automatic mode");
            db.Automatic(source,false);
            check(db.Get(source).Version==a.Id && db.Get(source).ManualGroups!.Length==2,"automatic off restores ordered manual groups");
        }
        var wallet=Lab("receipts");
        using(var db=new Ledger(wallet,time))
        {
            (a,b)=Setup(db);
            var balance=db.Bind("a","sub2api","https://example.invalid",null);
            db.Observe(balance,new(db.Now,10));
            Add(db,"before","old");
            time.Step(10);Add(db,"1","one",100);Add(db,"2","two",200);
            db.AssignSession(source,db.ReadMonitor(source,null).Sessions.Single(x=>x.Serial==2).Session,b.GroupId);
            time.Step(50);Add(db,"3","one",900);
            db.Observe(balance,new(db.Now,14.70m));
            db.Observe(balance,new(db.Now,14.70m));
            check(db.Observations("a").First().Observation is {Net:5,LocalEstimate:.3m,BalanceDelta:4.7m,Candidate:5,Debit:null} &&
                db.WalletOf("a").Credit==5,"same minute +5 minus 0.30, excludes other providers and left endpoint");
            time.Step(1);Add(db,"4","two",1200);time.Step(1);
            db.Observe(balance,new(db.Now,14.5m));
            check(db.WalletOf("a").Credit==6,"masked one-unit recharge despite net decrease");
            time.Step(1);db.Fund("hand","a",2,0,null,null);time.Step(1);db.Observe(balance,new(db.Now,16.4m));
            check(db.Diary("a",0,default,true).Single() is {Pending:2,Income:6} && db.WalletOf("a").Credit==8,
                "rounded receipt matches existing manual deposit without double credit");
            db.Annotate(db.PendingFunds("a",0).Single().Observation.Id,new("关联",Link:"hand"));
            db.Fund("offline","a",10,1,null,null);
            check(db.Diary("a",0,default).Single() is {Income:18,Gift:1,Local:2.5m} &&
                db.Diary("a",0,default,true).Single() is {Income:8,Gift:0,Local:null},"local and remote journals are independent");
        }
        using(var db=new Ledger(wallet,time))
        {
            time.Step(600);db.Scan();
            var balance=db.Remote("a")!;
            db.Observe(balance,new(db.Now,16.4m));
            check(db.Diary("a",0,default,true).Single().Expense is {Amount:1.6m,Source:"含余额推算"} &&
                db.WalletOf("a").Credit==18,"restart closes net spend using rounded receipts once");
            time.Step(86400);
            check(db.DiaryPage("a",0,default,true,1) is {Days.Length:0,More:true} &&
                db.DiaryPage("a",1,default,true,1).Days.Single().Income==8,"single-view bounded day paging");
            reject(()=>db.DiaryPage("a",0,default,false,32),"journal page cap");
            var usage=db.Bind("a","New API","https://example.invalid","2");
            db.Observe(usage,new(db.Now,20,30));time.Step(4);Add(db,"5","two",1900);time.Step(1);
            db.Observe(usage,new(db.Now,24.61m,30.38m));
            check(db.Observations("a").First().Observation is {Net:5,Debit:.38m,Candidate:4.99m,LocalEstimate:null},
                "reliable cumulative debit wins, ceiling never changes debit");
            time.Step(1);db.Observe(usage,new(db.Now,25.61m,30.38m));
            check(db.Diary("a",0,default,true).First().Income==6,"rounding residual does not hide next deposit");
        }
    }
}
