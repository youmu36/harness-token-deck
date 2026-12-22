using Deck;
using System.Text.Json;

static class FieldChecks
{
    public static void Run(string root,ManualClock time,Action<bool,string> check,Action<Action,string> reject)
    {
        string Lab(string name)=>Directory.CreateDirectory(Path.Combine(root,name)).FullName;
        time.Set("2026-12-13T23:50:00+08:00");
        var q=new Quote("USD",1000000,new(2,.2m,0,10),Threshold:272000,Above:new(4,1,0,20),
            Peak:new(1,.1m,0,5),Weekdays:[1,7],Hours:[9,23]);
        q.Validate();
        reject(()=>(q with {Hours=[]}).Validate(),"empty hours rejected");
        reject(()=>(q with {Weekdays=[0]}).Validate(),"weekday bounds");
        reject(()=>(q with {Hours=[24]}).Validate(),"invalid hour");
        check(q.Cost(new(272000,0,0,0),1,540,weekday:2)==.544m &&
            q.Cost(new(272001,0,0,0),1,540,weekday:2)==1.088004m,"272k inclusive base, over limit whole request");
        check(q.Cost(new(1000000,0,0,0),1,599,weekday:7)==1 &&
            q.Cost(new(1000000,0,0,0),1,600,weekday:7)==4 &&
            q.Cost(new(1000000,0,0,0),1,1380,weekday:1)==1 &&
            q.Cost(new(1000000,0,0,0),1,1380)==null,"peak hours non-contiguous, Sunday and Monday");
        var path=Lab("periods-new");
        using(var db=new Ledger(path,time))
        {
            var batch=db.BatchQuotes("z,RMB,1000000,2,10,.2,",true);
            check(batch[0].Quote is {Currency:"CNY",Prices:{Input:2,Output:10,Read:.2m,Write:0}} &&
                db.BatchQuotes("x,USD,1000000,2,.2,1,10",false,legacyOrder:true)[0].Quote?.Prices==new Rates(2,.2m,1,10),"new and explicit legacy import order");
            db.Model("a","待分组",q);
            db.Model("z","待分组",q);
            check((string)db.One("SELECT name FROM models ORDER BY rowid DESC LIMIT 1")! == "a","editing does not change model addition order");
            db.Configure("Codex",Lab("group-timeline"),true,false,true);
            db.Create(new("p","P","USD"),40);
            var group=db.Publish("p","standard",1,["a"]);
            db.Switch("Codex",group.Id);
            var binding=db.Bind("p","New API","https://example.invalid","42");
            void Read(decimal b,decimal used)=>db.Observe(binding,new(db.Now,b,used,500000));
            void Add(string key,string session)=>db.Commit(db.Get("Codex"),"fixture",new(new(),
                [new(key,session,"a",db.Now,new(1000000,0,0,0))],false,0),false,null);
            Read(20,10);Add("one","s");time.Step(60);
            Read(19.9m,10.069274m);time.Step(30);Read(19.9m,10.1m);
            check(db.Wallets().Accounts.Single().Credit==0 && db.Movements("p").Length==0 && db.Observations("p").Length==1,
                "opposing 0.030726 changes produce neither payment nor report");
            var next=db.Publish("p","renamed",.5m,["a"],group.GroupId);
            Add("two","s");time.Step(30);Read(19.793246m,10.105466m);time.Step(30);Read(19.859068m,10.140932m);
            check(db.Observations("p").Length==1 && db.Wallets().Accounts.Single().Paid.Count==0,"0.065822 + 0.035466 is not a recharge");
            var first=db.Branches("Codex").Single();
            var old=db.Preview(new("Codex",next.Id,[first.Id]));
            var current=db.Publish("p","renamed",2,["a"],group.GroupId);
            reject(()=>db.Confirm(old.Id),"reprice detects stale target rate");
            reject(()=>db.Switch("Codex",group.Id),"retired quote not selectable");
            time.Step(100);Add("three","parallel");
            var report=db.PublishedStats(new(GroupId:group.GroupId,Analysis:true,IncludeToday:true));
            check(db.Get("Codex").Version==current.Id && report.Groups.Count==1 && report.Total.Count==3 &&
                report.Groups[group.GroupId].Cost["USD"]==3.5m && report.Trends[group.GroupId].Values.Single().Cost["USD"]==3.5m &&
                JsonSerializer.SerializeToElement(db.Catalog(),Ledger.Json).GetProperty("versions").GetArrayLength()==1,
                "manual group follows new rates, one group filter and actual historic costs");
            Read(19.859068m,10.140932m);
            time.Step(320);db.Scan();Read(19.859068m,10.140932m);
            check(db.Movements("p").Single() is { Kind:"本地消费",Amount:-1.5m } &&
                db.Remote("p")!.Period!=null && db.Observations("p").Length==1,"only the ended branch settles while wallet still active");
            time.Step(160);db.Scan();Read(19.8m,10.2m);
            check(db.Movements("p").Length==2 && db.Observations("p").Length==1,"ongoing debit delays account summary");
        }
        using(var db=new Ledger(path,time))
        {
            var b=db.Remote("p")!;
            void Read(decimal balance,decimal used){time.Step(1);db.Observe(b,new(db.Now,balance,used,500000));}
            Read(19.8m,10.2m);Read(19.8m,10.2m);db.Scan();
            check(db.Observations("p").Length==2 && db.Observations("p")[0].Observation is {Kind:"静默汇总",Debit:.2m,Net:null} &&
                db.Movements("p").All(m=>m.Kind!="远程消费") &&
                db.WalletOf("p").Balance==36.5m,"restart resumes one remote summary without debiting local funds");
            Read(20.799999m,10.2m);Read(20.799999m,10.2m);
            check(db.Wallets().Accounts.Single().Credit==0,"0.999999 is below the automatic threshold");
            Read(21.799999m,10.2m);Read(21.799999m,10.2m);
            check(db.Wallets().Accounts.Single().Credit==1,"1.00 is sufficient");
            Read(19.799999m,10.2m);Read(21.799999m,10.2m);
            check(db.Wallets().Accounts.Single().Credit==1,"release of a temporary hold is not income");
            Read(21.799999m,10.2m);Read(22.799999m,10.3m);
            check(db.Wallets().Accounts.Single().Credit==3m,"integer recharge after threshold, preserve measured debit");
            Read(200,0);
            check(db.Wallets().Accounts.Single().Credit==3m && db.Remote("p")!.Period==null,"reset cannot trigger income");
            var branch=db.Branches("Codex").Last();
            var plan=db.Preview(new("Codex",db.Get("Codex").Version!,[branch.Id]));
            db.Confirm(plan.Id);
            check(db.Movements("p").Single(m=>m.Kind=="消费调整").Amount==-2.5m,"one repricing difference per branch");
        }
        using(var db=new Ledger(Lab("balance-only"),time))
        {
            db.Create(new("p","P","CNY"),30);
            var b=db.Bind("p","DeepSeek","",null);
            void Read(decimal value){time.Step(2);db.Observe(b,new(db.Now,value));}
            Read(10);Read(9);Read(8);Read(8);Read(8);
            check(db.Movements("p").Length==0 && db.Observations("p")[0].Observation.Net==-2 && db.Observations("p").Length==2,"balance-only net is not exact debit");
            Read(8.99999m);Read(9.99999m);
            db.Fund("manual","p",.05m,0,null,null);
            check(db.Wallets().Accounts.Single().Credit==1.05m,"CNY automatic floor with manual small payment");
        }
        time.Set("2026-12-14T23:59:00+08:00");
        using(var db=new Ledger(Lab("long-branch"),time))
        {
            db.Create(new("p","P","USD"));
            db.Configure("Codex",Lab("continuous"),true,false,true);
            db.Model("m","待分组",new("USD",1,new(1,0,0,0)));
            var v=db.Publish("p","primary",1,["m"]);
            db.Switch("Codex",v.Id);
            var start=db.Now;
            var batch=Enumerable.Range(0,1005).Select(i=>new Usage($"event-{i}","continuous","m",start+i*100,new(1,0,0,0))).ToList();
            time.Step(101);
            db.Commit(db.Get("Codex"),"fixture",new(new(),batch,false,0),false,null);
            time.Step(480);db.Scan();db.Scan();
            check(db.Movements("p").Single() is {Amount:-1005,Day:"2026-12-15"} &&
                db.Diary("p",0,default).Select(d=>d.Estimate).SequenceEqual(new decimal?[]{405,600}),
                "1005 events across midnight settle once, diary retains original days");
            db.Commit(db.Get("Codex"),"fixture",new(new(),[new("late","continuous","m",start+1500,new(1,0,0,0))],false,0),false,null);
            db.Scan();
            check(db.Movements("p").Single().Amount==-1006 && db.WalletOf("p").Balance==-1006,"late usage amends the same branch without another debit");
        }
        var legacy=Lab("upgrade-103");
        using(var db=new Ledger(legacy,time))
        {
            db.Create(new("p","P","USD"),30);
            var binding=db.Bind("p","New API","https://example.invalid","1");
            db.Observe(binding,new(db.Now,10,0));
            foreach(var (id,paid) in new[]{("jitter",(decimal?)null),("manual",.3m)})
            {
                time.Step(1);
                var day=Rules.Day(db.Now,480);
                var e=new Evidence(id,"p",binding.Id,db.Now-1,db.Now,day,10,.030726m,.030726m);
                db.Run("INSERT INTO evidence VALUES($0,'p',$1,$2,$3)",id,binding.Id,day,Ledger.Pack(e));
                db.Run("INSERT INTO movements VALUES($0,'p',$1,$2)","remote:"+id,day,Ledger.Pack(new Movement("remote:"+id,"p",day,"远程充值",.030726m,.030726m,paid,"USD",At:db.Now)));
                db.Run("INSERT INTO config VALUES($0,$1)","mark:"+id,Ledger.Pack(new Marker("充值",.030726m,paid,"USD")));
            }
            db.Model("m","待分组",q);
            var old=db.Publish("p","original",1,["m"]);
            db.Switch("Codex",old.Id);
            var source=db.Get("Codex");
            db.Publish("p","original",2,["m"]);
            db.Run("UPDATE config SET v=$0 WHERE k='Codex'",Ledger.Pack(source));
            db.Run("INSERT INTO config VALUES('ratio:legacy',$0)",Ledger.Pack(new FactorLink("p","original","public","temporary",true)));
            Scenario.Downgrade(db);
            db.Run("DROP TABLE import_files; DROP TABLE reprice_members; DROP TABLE file_stamps; DROP TABLE calibrations; DROP INDEX provider_time; DROP TABLE price_history; DROP TABLE remote_reports; DROP INDEX branch_pending; DROP INDEX last_activity; PRAGMA user_version=103");
        }
        using(var db=new Ledger(legacy,time))
        {
            check(db.Version(db.Get("Codex").Version!).Factor==2 && db.One("SELECT 1 FROM config WHERE k='ratio:legacy'")==null,
                "upgrade follows the current price and stops obsolete public synchronization");
            check(db.SmallReceipts("p").Single().Id=="remote:jitter" && db.Wallets().Accounts.Single().Credit==.061452m,"upgrade offers review without silently changing money");
            reject(()=>db.DismissSmall("p",["remote:jitter","remote:manual"]),"manual overrides excluded, invalid review rolls back");
            db.DismissSmall("p",["remote:jitter"]);
            check(db.Wallets().Accounts.Single().Paid["USD"]==.3m && db.Wallets().Accounts.Single().Credit==.030726m &&
                !db.Observations("p").Any(r=>r.Observation.Id=="jitter") && db.SmallReceipts("p").Length==0 &&
                db.WalletOf("p").Balance==30 && db.Remote("p")!.Last!.Balance==10 && db.Diary("p",0,default).Single().Income==.030726m,
                "review removes false credit and default payment only");
            reject(()=>db.Annotate("jitter",new("充值")),"discarded noise cannot reappear");
        }
    }
}
