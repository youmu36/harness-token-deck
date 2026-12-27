using Deck;

static class SessionDetailChecks
{
    public static void Run(string root,Action<bool,string> check)
    {
        ManySessions(root,check);
        var clock=new ManualClock();
        clock.Set("2026-12-25T23:55:00+08:00");
        using var db=new Ledger(Scenario.Folder(root,"session-details"),clock);
        const string source="Codex";
        db.Configure(source,Scenario.Folder(root,"session-details-logs"),true,false,true);
        db.Create(new("p","P","USD"));
        db.Model("m","待分组",Scenario.Standard);
        db.Switch(source,db.Publish("p","标准",1,["m"]).Id);
        clock.Step(1);
        void Add(string key,string raw,long read,string model="m",long? at=null)
        {
            var ms=at??db.Now;
            db.Live(source,new(key,raw,model,ms,new(100,read,0,20),1000,Started:ms-1000));
        }
        Add("a","a",10);clock.Step(500);Add("b","a",80);
        Add("c","c",20,"missing");
        var today=db.UsageSessions(source,false,0);
        var rolling=db.UsageSessions(source,true,0);
        var monitor=db.ReadMonitor(source,null);
        var recent=monitor.Sessions.Single(s=>s.Unknown==0);
        var single=today.Sessions.Single(x=>x.Unknown==0);
        var full=rolling.Sessions.Single(x=>x.Unknown==0);
        check(today.Sessions.Length==2 && single.Count==1 && single.Rate==80 && single.Day=="2026-12-25" &&
            single.Started==recent.Started && single.Tps==20 && single.Tokens==120,"today filters by request day, keeps original session start and timing");
        check(full.Branches.Count==2 && full.Rate==45 && full.Rate==recent.Rate && full.Tps==recent.Tps &&
            full.AverageTps==recent.AverageTps && full.Basis==recent.Basis && full.Cost["USD"]==recent.Cost["USD"] &&
            full.Tokens==recent.Tokens && full.Model==recent.Model,"rolling session agrees with monitor counters, TPS and exact estimate");
        var report=db.SessionCosts(new(IncludeToday:true));
        check(report.Sessions.Single(x=>x.Unknown==1).Cost.Count==0 && report.Sessions.Single(x=>x.Unknown==0).AverageTps==20,
            "cost page shares session measurements, unknown amount is not zero");
        check(db.SessionCosts(new(IncludeToday:true,Categories:["OpenAI"])).Sessions.Length==0 &&
            db.SessionCosts(new(IncludeToday:true,Categories:["待分组"],Model:"m")).Sessions.Single().Tokens==240,
            "session details respect category and model intersections for the same report scope");
        clock.Step(86400-500);
        check(db.UsageSessions(source,true,0).Sessions.Sum(s=>s.Tokens)==360,"rolling exact 24h boundary included");
        clock.Step(.001);
        check(db.UsageSessions(source,true,0).Sessions.Sum(s=>s.Tokens)==240,"rolling expired request drops without losing session");
        clock.Step(600);
        for(int i=0;i<26;i++)Add("new"+i,"session"+i,i);
        var one=db.UsageSessions(source,false,0);var two=db.UsageSessions(source,false,1);
        check(one.Sessions.Length==25 && one.More && two.Sessions.Length==1 && !two.More &&
            one.Sessions.Concat(two.Sessions).Select(x=>x.Serial).SequenceEqual(Enumerable.Range(1,26).Reverse().Select(i=>(long)i)),
            "25-item ledger pages use descending session numbers at tied starts");
        clock.Step(10*86400);db.Scan();db.Summarize();db.Compact();
        check(db.SessionCosts(new(Mode:"30",Categories:["OpenAI"])).Sessions.Length==0,
            "category scope also filters archived session branches");
        var past=db.SessionCosts(new(Mode:"30",Page:1)).Sessions.Single(s=>s.Branches.Count==2);
        check(past.Tps==recent.Tps && past.Rate==recent.Rate && past.AverageTps==recent.AverageTps &&
            past.Cost["USD"]==recent.Cost["USD"],"retained branches keep hit and speed counters without original facts");
    }

    static void ManySessions(string root,Action<bool,string> check)
    {
        var time=new ManualClock();time.Set("2026-12-25T12:00:00+08:00");
        using var db=new Ledger(Scenario.Folder(root,"session-volume"),time);
        const int size=12000;
        const string source="Codex";
        var stamp=db.Now;
        var day=Rules.Day(stamp,480);
        var item=new Fact(source,new("one","one","test",stamp,new(10,5,0,10),1000),day,480,1,Amount:0.000001m,Currency:"USD");
        db.Run("""
            WITH RECURSIVE ids(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM ids WHERE i<$0)
            INSERT INTO session_numbers SELECT printf('session-%06d',i),$1,$2,$3-$0+i,i FROM ids;
            INSERT INTO branches SELECT serial,source,session,session,1,started,started,day,'test' FROM session_numbers;
            INSERT INTO facts(source,at,day,branch,model,amount,data)
                SELECT source,started,day,serial,'test','0.000001',
                    CASE WHEN serial<=$0-50 THEN 'unread' ELSE json_set($4,'$.u.at',started) END FROM session_numbers;
            """,size,source,day,stamp,Ledger.Pack(item));
        var allocated=GC.GetAllocatedBytesForCurrentThread();
        var sw=System.Diagnostics.Stopwatch.StartNew();
        var first=db.UsageSessions(source,false,0);
        var second=db.UsageSessions(source,false,1);
        var report=db.SessionCosts(new(IncludeToday:true));
        sw.Stop();
        var bytes=GC.GetAllocatedBytesForCurrentThread()-allocated;
        Console.WriteLine($"12000 sessions, 3 pages: {sw.Elapsed.TotalMilliseconds:F2} ms, {bytes} managed bytes allocated");
        check(first.Sessions.Length==25 && first.Sessions.First().Serial==size && second.Sessions.Last().Serial==size-49 &&
            first.More && second.More && report.Sessions.Sum(x=>x.Tokens)==500 && report.Sessions.All(x=>x.Cost["USD"]==0.000001m),
            "12k sessions, only the selected identities can have their fact payloads decoded");
        time.Step(90*86400);
        sw.Restart();
        var empty=db.UsageSessions(source,true,0);
        var emptyReport=db.SessionCosts(new(IncludeToday:true));
        sw.Stop();
        Console.WriteLine($"12000 older sessions, 2 empty scopes: {sw.Elapsed.TotalMilliseconds:F2} ms");
        check(empty.Sessions.Length==0 && emptyReport.Sessions.Length==0,"empty scopes do not decode any older facts");

        // 24 new sessions and 26 sessions that began earlier but are still receiving requests.
        db.Run("""
            UPDATE branches SET last=$1 WHERE id>$0-50;
            UPDATE facts SET at=$1,day=$2,data=json_set(data,'$.u.at',$1) WHERE branch>$0-50;
            UPDATE session_numbers SET started=$1-$0+serial,day=$2 WHERE serial>$0-24;
            """,size,db.Now,Rules.Day(db.Now,480));
        var head=db.UsageSessions(source,true,0);
        var tail=db.UsageSessions(source,true,1);
        check(head.More && !tail.More && head.Sessions.Last().Started<stamp &&
            head.Sessions.Concat(tail.Sessions).Select(s=>s.Serial).SequenceEqual(Enumerable.Range(size-49,50).Reverse().Select(i=>(long)i)),
            "late continuations paginate after recent starts, including a full page of earlier sessions");
    }
}
