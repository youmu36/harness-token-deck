using Deck;
using Deck.Sources;
using System.Text;
using System.Text.Json;
using static System.IO.Path;

static class ReportChecks
{
    sealed class Endpoint(Func<string,string> respond):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel)
        {
            var path=request.RequestUri!.AbsolutePath;
            if(request.RequestUri.Host!="example.invalid")throw new Exception("unexpected host");
            return Task.FromResult(new HttpResponseMessage {Content=new StringContent(respond(path))});
        }
    }

    static async Task Login(Action<bool,string> check)
    {
        const string host="https://example.invalid",email="sample@example.invalid";
        int posts=0;
        var fail="public";
        using var http=new HttpClient(new Endpoint(path=>{
            if(path.Contains("login"))posts++;
            if(path.EndsWith(fail,StringComparison.Ordinal))throw new TaskCanceledException();
            if(fail=="me" && path.EndsWith("login",StringComparison.Ordinal))
                return """{"code":0,"data":{"user":{"id":1},"access_token":"fixture"}}""";
            return path.EndsWith("public",StringComparison.Ordinal)?"""{"code":0,"data":{}}""":
                """{"code":0,"data":{"temp_token":"temporary","requires_2fa":true}}""";
        }));
        var client=new RemoteClient(http,_=>throw new Exception());
        async Task<bool> Timeout(string stage)
        {
            try{await client.SignIn(host,email,"sample",()=>"123456",default);return false;}
            catch(InvalidDataException ex){return ex.Message.Contains(stage+"超时")&&ex.Message.Contains("重试");}
        }
        check(!RemoteClient.ValidEmail("@bad")&&!RemoteClient.ValidEmail("A <a@x>")&&RemoteClient.ValidEmail(email),"local email validation");
        check(await Timeout("读取站点设置")&&posts==0,"settings timeout before submitting password");
        fail="login";
        check(await Timeout("登录账户")&&posts==1,"login timeout never replays password");
        fail="2fa";
        check(await Timeout("核对动态码")&&posts==3,"2FA timeout never replays code");
        try{await client.SignIn(host,email,"sample",()=>null,default);throw new Exception("cancel");}
        catch(RemoteClient.LoginCancelled){check(posts==4,"2FA explicitly cancelled without second POST");}
        try{await client.SignIn(host,email,"sample",()=>"12345x",default);throw new Exception("invalid OTP");}
        catch(InvalidDataException){check(posts==5,"six digits only");}
        fail="me";
        check(await Timeout("核对账户")&&posts==6,"owner timeout has a distinct stage without replay");
        fail="2fa";
        using var stop=new CancellationTokenSource();
        try{await client.SignIn(host,email,"sample",()=>{stop.Cancel();return "123456";},stop.Token);throw new Exception("cancel");}
        catch(OperationCanceledException){check(posts==7,"external cancellation must not post a code or become a timeout");}
    }

    static void Evidence(string root,ManualClock time,Action<bool,string> check)
    {
        using var db=new Ledger(Combine(root,"evidence"),time);
        const string source="WorkBuddy";
        var input=Directory.CreateDirectory(Combine(root,"evidence-input")).FullName;
        time.Set("2026-12-01T00:00:00+08:00");
        var first=db.Now;
        db.Configure(source,input,true,false,true);
        db.Create(new("p","test","USD"),100);
        db.Model("m","OpenAI",new("USD",1000000,new(2,.2m,1,10)));
        var old=db.Publish("p","同名组",1,["m"]);
        db.Switch(source,old.Id);
        Filter f=new(Analysis:true,Topic:"成本",Mode:"month",Overview:true);
        check(db.Stats(f) is {From:"2026-12-01",To:"2026-11-30",Periods.Count:0,Total.Count:0} &&
            db.ModelsReport(f,true,null).Rows.Count==0 && db.Candidates(f,false,default).Length==0,
            "first day of month has no completed days or phantom candidates");
        void Add(string id,long at)=>db.Commit(db.Get(source),id,new(new(),
            [new(id,id,"m",at,new(500000,0,0,0))],false,0),false,null);
        time.Step(20);Add("first",db.Now);
        db.ChangeState("p",old.GroupId,"deleted");
        time.Step(10);
        var replacement=db.Publish("p","同名组",0,["m"]);
        db.Switch(source,replacement.Id);
        time.Step(10);Add("second",db.Now);
        time.Step(86400);Add("third",db.Now);
        db.Summarize();
        var report=db.Stats(f);
        check(report.Groups.Count==2 && report.Groups[old.GroupId].Cost["USD"]==1m &&
            report.Groups[replacement.GroupId].Cost["USD"]==0m && db.Stats(f with {GroupId=old.GroupId}).Total.Count==1 &&
            db.ModelsReport(f with {Model="m",GroupId=replacement.GroupId},false,null).Rows.Single().Cost is {Free:true},
            "recreated group keeps a distinct identity and priced zero remains free");
        var receipt=db.Reconcile("p",first,first+86400000,9,true);
        var query=f with {Revision=report.Revision};
        JsonElement Actual(Filter filter)=>JsonSerializer.SerializeToElement(db.AccountEvidence(filter,default),Ledger.Json).GetProperty("actual");
        check(Actual(query).GetProperty("p").GetProperty("amount").GetDecimal()==9,"published whole-account charge is visible");
        db.Refund(receipt.Id,0,2);
        check(Actual(query).GetProperty("p").GetProperty("amount").GetDecimal()==7 &&
            db.Stats(f).Revision==report.Revision,"a refund refreshes independently of the published revision");
        check(new[]{query with {Topic="缓存"},query with {Model="m"},query with {WithinGroup=old.GroupId},
            query with {GroupId=replacement.GroupId},query with {Source=source},query with {Categories=["OpenAI"]},
            query with {Revision=-1}}.All(x=>!Actual(x).EnumerateObject().Any() && db.ActualCharges(x).Count==0),
            "cost evidence rejects stale revisions, other topics and narrow scopes");
        Add("late",first+60000);
        check(db.ActualCharges(query).Count==0 && !Actual(query).EnumerateObject().Any(),"pending correction suspends account comparisons");
        db.Summarize(complete:false);
        var partial=db.Stats(f);
        check(partial.Incomplete && db.ActualCharges(f).Count==0 && !Actual(f with {Revision=partial.Revision}).EnumerateObject().Any(),
            "unverified historical days withhold account charges");
        db.Summarize();
        check(db.Stats(f).Total.Count==3 && db.ActualCharges(f)["p"].Amount==7 && !Actual(query).EnumerateObject().Any(),
            "late publication restores matching charges only for the new revision");
    }

    static async Task ConcurrentReads(string root,ManualClock time,Action<bool,string> check)
    {
        time.Set("2026-12-08T10:00:00+08:00");
        using var db=new Ledger(Combine(root,"concurrent"),time);
        var dir=Directory.CreateDirectory(Combine(root,"concurrent-logs")).FullName;
        db.Configure("Claude Code",dir,true,false,true);
        db.Create(new("a","A","USD"),100);
        db.Model("m","OpenAI",new("USD",1000000,new(2,.2m,1,10)));
        db.Switch("Claude Code",db.Publish("a","default",1,["m"]).Id);
        void Append(int n)=>File.AppendAllText(Combine(dir,"events.jsonl"),JsonSerializer.Serialize(new{
            type="assistant",sessionId="s",timestamp=time.GetUtcNow().ToString("O"),
            message=new{id="event-"+n,model="m",usage=new{input_tokens=500000,cache_read_input_tokens=0,cache_creation_input_tokens=0,output_tokens=0}}
        })+"\n");
        Filter f=new(Analysis:true,IncludeToday:true,Overview:true,Topic:"成本");
        time.Step(1);Append(1);db.Scan(true);db.Summarize();
        var before=db.Stats(f);
        using var release=new ManualResetEventSlim();
        var committed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        db.Committed+=()=>{committed.TrySetResult();release.Wait(TimeSpan.FromSeconds(8));};
        time.Step(5);Append(2);
        var scan=Task.Run(()=>db.Scan(true));
        try
        {
            await committed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var pending=db.Stats(f);
            var details=db.Details(f with {Revision=before.Revision});
            check(db.Scan(true)=="更新中" && pending.Pending && pending.Revision==before.Revision &&
                pending.Total.Cost["USD"]==1 && details.Rows.Single().Value.Count==1 && db.WalletOf("a").Spent==2,
                "during a scan both report readers share the last publication, with no duplicate collection");
        }
        finally{release.Set();await scan;}
        db.Summarize();
        var updated=db.Stats(f);
        check(updated.Revision>before.Revision && updated.Total.Cost["USD"]==2 &&
            db.Details(f with {Revision=before.Revision}).Rows.Count==0,"atomic refresh rejects a late detail page");
    }
    public static async Task Run(string root,ManualClock time,Action<bool,string> check,Action<Action,string> reject)
    {
        await Login(check);
        Evidence(root,time,check);
        await ConcurrentReads(root,time,check);
        time.Set("2026-12-15T12:00:00+08:00");
        var input=Directory.CreateDirectory(Combine(root,"inputs")).FullName;
        using var db=new Ledger(Combine(root,"book"),time);
        const string source="WorkBuddy";
        db.Configure(source,input,true,false,true);
        db.Create(new("usd","Local","USD"),1000);
        db.Create(new("cny","Other","CNY"),500);
        var names=Enumerable.Range(0,36).Select(i=>"m-"+i.ToString("00")).ToArray();
        for(int i=0;i<names.Length;i++)db.Model(names[i],i%2==0?"OpenAI":"Anthropic",new("USD",1000000,new(2,.2m,1,10)));
        db.Model("missing","待分组",null);
        var a=db.Publish("usd","线路",1,names);
        var b=db.Publish("cny","线路",1,[]);
        db.Switch(source,a.Id);
        var items=names.Select((model,i)=>new Usage("req-"+i,"s"+i,model,db.Now,new(50000+i,0,0,10),1000)).ToList();
        db.Commit(db.Get(source),"a",new(new(),items,false,0),false,null);
        time.Step(1);db.Switch(source,b.Id);
        db.Commit(db.Get(source),"b",new(new(),[new("miss","other","missing",db.Now,new(100000,30000,0,15),1000)],false,0),false,null);
        time.Step(86400);db.Summarize();
        Filter f=new(Analysis:true,Topic:"成本",Overview:true);
        var cost=db.Stats(f);
        var cache=db.Stats(f with {Topic="缓存"});
        check(cost.ModelCount==37 && cost.Models.Count==0 && cost.Groups.Count==2 &&
            cost.MissingByDay["2026-12-15"].SetEquals(["CNY"]),"overview defers models and tracks missing currency separately");
        check(cache.Total.Classified==37 && cache.Total.Breaks==36 && cache.Total.LargeMisses==1 &&
            cache.Trends[b.GroupId].Values.Single() is CachePoint{Read:30000,Covered:100000,Samples:1},"cache numerators and classified per-request incidents");
        var values=db.ModelsReport(f,false,null);
        check(values.More && values.Rows.All(x=>x.Cost is {TokensPerUnit:>0}) &&
            db.ModelsReport(f with {Page=1},false,null).Rows.Last().Cost is {Currency:"CNY",Priced:0,Free:false},
            "unpriced observations never displace comparable rates on page one");
        var costJson=JsonSerializer.SerializeToElement(cost,Ledger.Json).GetProperty("trends").GetProperty(a.GroupId).GetProperty("2026-12-15");
        check(costJson.GetProperty("cost").GetProperty("USD").GetDecimal()==cost.Total.Cost["USD"] && !costJson.TryGetProperty("rate",out _),
            "cost points keep exact currency values");
        var json=JsonSerializer.SerializeToElement(cache,Ledger.Json).GetProperty("trends").GetProperty(a.GroupId).GetProperty("2026-12-15");
        check(!json.TryGetProperty("priced",out _)&&!json.TryGetProperty("cost",out _)&&!json.TryGetProperty("speed",out _),"cache trend omits unrelated heavy fields");
        var category=f with {Categories=["OpenAI","Anthropic"]};
        var selected=category with {Categories=["Anthropic"]};
        check(db.Stats(category).Total.Count==36 && db.Stats(selected).Total.Count==18 &&
            db.Stats(selected with {Model=names[0]}).Total.Count==0 && db.Stats(selected with {Provider="cny"}).Total.Count==0,
            "category union intersects exact model and provider without widening");
        check(db.ModelsReport(selected,true,null).Rows.Count==18 && db.ModelsReport(selected,false,null).Rows.Count==18 &&
            db.ModelsReport(selected with {Source="Codex"},false,new(900000,800000,0,100000)).Rows.Count==18,
            "categories apply to session TPS, value, and current quotes independent of historical source");
        check(db.Candidates(f with {Model=names[0],Provider="usd"},false,default).Length==36 &&
            db.Candidates(f with {Source="Codex"},false,default).Length==0 && db.Candidates(f with {Source="Codex"},true,default).Length==36,
            "candidate facets ignore selection and distinguish quote pool");
        var ordered=category with {Sort="USD",Desc=true,Revision=cost.Revision};
        var first=db.Details(ordered);var next=db.Details(ordered with {Page=1});
        check(first.Rows.Keys.Concat(next.Rows.Keys).SequenceEqual(names.Reverse()) && first.Matched==36 && first.More && !next.More,
            "decimal sort across all 36 before pagination");
        var numbers=new DetailPage(1,0,false,new(){["20"]=new(),["3"]=new()});
        check(JsonSerializer.SerializeToElement(numbers,Ledger.Json).GetProperty("keys").EnumerateArray()
            .Select(x=>x.GetString()).SequenceEqual(["20","3"]),"preserve server ordering for numeric model names");
        var part=db.Details(ordered with {Search="M-33",WithinGroup=a.GroupId,Page=1});
        check(part is {Page:0,Matched:1,Total:36} && part.Rows.Keys.Single()==names[33] &&
            db.Details(ordered with {WithinGroup=b.GroupId}).Matched==0 && db.Stats(f).Total.Count==37,
            "local search, incompatible group, out-of-range page and unchanged global total");
        check(db.Details(ordered with {Revision=-1}).Rows.Count==0 && db.ActualCharges(category).Count==0,
            "stale details rejected and no account money on category scope");
        var catalog=JsonSerializer.SerializeToElement(db.Catalog(default,"usd"),Ledger.Json);
        var header=catalog.GetProperty("versions").EnumerateArray().Single();
        check(!catalog.TryGetProperty("models",out _)&&!header.TryGetProperty("quotes",out _)&&header.GetProperty("modelCount").GetInt32()==36 &&
            db.Wallets(default,"usd").Accounts.Single().Provider.Id=="usd","supplier list omits quotes and wallet detail is provider scoped");
        check(JsonSerializer.SerializeToElement(db.GroupEditor(a.Id,default),Ledger.Json).GetProperty("quotes").EnumerateObject().Count()==36,
            "group editor reads only the selected edition");
        foreach(var mode in new[]{"analysis","settings"})
        {
            var nav=JsonSerializer.SerializeToElement(db.Navigation(default,mode),Ledger.Json);
            check(nav.GetProperty("accounts").EnumerateArray().All(row=>!row.TryGetProperty("available",out _)) &&
                nav.GetProperty("models").GetArrayLength()==(mode=="analysis"?37:0),
                mode+" navigation excludes balance and unrelated models");
        }
        var complete=db.Wallets();
        var cards=JsonSerializer.SerializeToElement(db.WalletPage(null,default),Ledger.Json);
        check(cards.GetProperty("overview").GetRawText()==Ledger.Pack(complete.Overview) &&
            cards.GetProperty("accounts").EnumerateArray().All(row=>!row.TryGetProperty("pendingSpend",out _) &&
                row.GetProperty("thisMonth").GetRawText()==Ledger.Pack(complete.Accounts.Single(x=>
                    x.Provider.Id==row.GetProperty("provider").GetProperty("id").GetString()).ThisMonth)),
            "wallet cards match exact charges and summaries without branch details");
        var single=JsonSerializer.SerializeToElement(db.WalletPage("usd",default),Ledger.Json).GetProperty("accounts").EnumerateArray().Single();
        var full=complete.Accounts.Single(x=>x.Provider.Id=="usd");
        check(!single.TryGetProperty("month",out _) && single.GetProperty("postedSpend").GetDecimal()==full.PostedSpend &&
            single.GetProperty("pendingSpend").GetDecimal()==full.PendingSpend && single.GetProperty("wallet").GetRawText()==Ledger.Pack(full.Wallet),
            "opened wallet skips month totals and preserves pending amounts");
        db.Publish("usd","线路",2,names);
        reject(()=>db.GroupEditor(a.Id,default),"editor rejects an obsolete edition");
        var path=Combine(input,"large.jsonl");
        string line=JsonSerializer.Serialize(new{id="sample",sessionId="s",timestamp=db.Now,requestModelId="m",
            providerData=new{rawUsage=new{prompt_tokens=10,completion_tokens=5}}});
        File.WriteAllText(path,"\uFEFF"+line+"\n"+new string('x',8388609)+"\n"+new string(' ',72000)+line);
        var batch=Reader.Read(source,Reader.Freeze(path),new(),default);
        check(batch.Items.Count==1 && batch.Invalid==1 && batch.Cursor.Position<new FileInfo(path).Length,
            "8 MiB limit, BOM and incomplete crossing line retain cursor");
        File.AppendAllText(path,"\n");
        var rest=Reader.Read(source,Reader.Freeze(path),batch.Cursor,default);
        check(rest.Items.Count==1 && rest.Cursor.Position==new FileInfo(path).Length && rest.Bytes<80000,"append resumes at partial line");
        File.WriteAllText(path,line+"\n");
        var rewrite=Reader.Read(source,Reader.Freeze(path),rest.Cursor,default);
        check(rewrite.Items.Count==1&&rewrite.Bytes==new FileInfo(path).Length,"truncation resets byte cursor");
        var monitor=Enumerable.Range(0,1100).Select(i=>new Usage("extra-"+i,"extra-"+i,"m-00",db.Now,new(100,40,0,10),1000)).ToList();
        db.Commit(db.Get(source),"load",new(new(),monitor,false,0),false,null);
        var cold=db.ReadMonitor(source,null);var keep=cold.Sessions.Last();
        db.ReadMonitor(source,keep.Session);
        var warm=db.ReadMonitor(source,keep.Session);
        var stats=db.MonitorStats;
        Console.WriteLine($"Monitor entries {stats.Sessions}, hits {stats.Hits}/{stats.Lookups}, active {warm.Sessions.Length}");
        check(warm.Sessions.Length==1100 && warm.Selected==keep.Session && stats.Sessions==1024 && stats.Hits>=2048,
            "bounded monitor cache keeps selection and all activity labels");
        time.Step(301);db.Scan(true);
        check(db.MonitorStats.Sessions==0,"idle monitor summary release");
        var tree=Directory.CreateDirectory(Combine(root,"directory")).FullName;
        db.Configure("Claude Code",tree,true,false,true);
        for(int i=0;i<4200;i++)File.WriteAllText(Combine(tree,$"{i:0000}.jsonl"),"");
        var watch=System.Diagnostics.Stopwatch.StartNew();
        var before=GC.GetAllocatedBytesForCurrentThread();
        db.Scan(true);
        var scanned=db.LastScan("Claude Code");
        Console.WriteLine($"4200 files, first scan {watch.ElapsedMilliseconds} ms, allocated {GC.GetAllocatedBytesForCurrentThread()-before} B");
        check(scanned is {Full:true,Files:4200,Parsed:32,Behind:true} && db.Get(source).Reviewed,"large directory and second source have independent boundaries");
        var firstPath=Ledger.Unpack<string>(db.One("SELECT v FROM config WHERE k='rotation:Claude Code'"));
        db.Scan();
        var nextPath=Ledger.Unpack<string>(db.One("SELECT v FROM config WHERE k='rotation:Claude Code'"));
        check(string.CompareOrdinal(firstPath,nextPath)<0 && db.LastScan("Claude Code") is {Full:true,Parsed:32},"overflow advances persisted rotation");
        for(int i=0;i<131 && db.Get("Claude Code").Behind;i++)db.Scan();
        check(!db.Get("Claude Code").Behind && (long)db.One("SELECT count(*) FROM file_stamps WHERE source='Claude Code'")! ==4200,
            "directory larger than notification capacity drains without skipping paths");
        db.Scan(true);
        check(db.LastScan("Claude Code") is {Full:true,Files:4200,Parsed:0,Bytes:0},"verified stamps avoid rereading large directory");
        const string day="2026-12-16";
        db.Run("BEGIN");
        for(int i=0;i<2001;i++){
            var row=new Movement("row"+i,"usd",day,"入账",1);
            db.Run("INSERT INTO movements VALUES($0,'usd',$1,$2)",row.Id,day,Ledger.Pack(row));
        }
        db.Run("COMMIT");
        var pages=Enumerable.Range(0,20).SelectMany(n=>(Movement[])db.Statement("usd",day,false,n)).Select(m=>m.Id).ToArray();
        check(pages.Length==2000 && pages.Distinct().Count()==2000 && pages[0]=="row2000" && pages[^1]=="row1",
            "twenty statement pages have stable ordering and no overlap");
        check(db.StatementPage("usd",day,false,19) is {More:true,Rows.Length:100} &&
            db.StatementPage("usd",day,false,20) is {More:false,Rows.Length:1},"statement lookahead preserves the tail");
        db.Run("DELETE FROM movements WHERE id='row0'");
        check(db.StatementPage("usd",day,false,19) is {More:false,Rows.Length:100},"no phantom page after exactly 2000 rows");
        db.Run("BEGIN");
        for(int i=0;i<100;i++)
        {
            var item=new Evidence("remote-"+i,"usd","fake",db.Now-1,db.Now,day,10,0,0);
            db.Run("INSERT INTO remote_reports VALUES($0,'usd',$1); INSERT INTO remote_days VALUES($0,'usd',$2)",
                item.Id,Ledger.Pack(item),day);
        }
        db.Run("COMMIT");
        check(db.StatementPage("usd",day,true,0) is {More:false,Rows:Funds[] {Length:100} observations} &&
            observations.First().Observation.Id=="remote-99","remote full batch ends at the same boundary");
    }
}
