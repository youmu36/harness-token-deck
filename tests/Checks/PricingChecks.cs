using Deck;
using System.Text.Json;

static class PricingChecks
{
    public static async Task Run(string root,ManualClock time,Quote quote,Action<bool,string> check,Action<Action,string> reject)
    {
        using var db=new Ledger(Path.Combine(root,"pricing-checks"),time);
        db.Create(new("p","Provider","USD"));
        db.Category(null,"custom");
        var batch=db.BatchQuotes("test,USD,1000000,2,.2,1,10",true,"custom");
        check(batch.Single().Category=="custom","batch import into chosen category");
        db.Model("other","custom",null);
        var group=db.Publish("p","local",1,["test"]);
        var custom=new Quote("USD",1000,new(1,1,1,1),false,1000,new(2,2,2,2),1320,180,new(3,3,3,3));
        var changes=new Dictionary<string,Quote>{{"test",quote},{"other",custom}};
        var next=db.Publish("p","local",.5m,["test","other"],group.GroupId,changes,group.Id);
        check(next.Quotes.Count==2 && next.Number==2 && db.Version(group.Id).Quotes.Count==1,"independent price group version and membership");
        check(next.Quotes["other"].Cost(new(1001,0,0,0),next.Factor,300)==1.001m &&
            next.Quotes["other"].Cost(new(1000,0,0,0),next.Factor,20)==1.5m,"group tier and overnight override use multiplier once");
        check(db.One("SELECT quote FROM models WHERE name='other'")==null,"local quote does not alter pool");
        reject(()=>db.Publish("p","local",1,["test"],group.GroupId,changes,group.Id),"reject stale editing after intervening version");
        changes["other"]=custom with {Peak=new(null,1,1,1)};
        reject(()=>db.Publish("p","local",.5m,["other"],group.GroupId,changes),"new peak requires all rates");
        changes["other"]=custom with {Currency="CNY"};
        reject(()=>db.Publish("p","local",1,["other"],group.GroupId,changes),"wallet currency required on override");
        db.Model("test","custom",null);
        db.Switch("Codex",db.Publish("p","local",2,["test"],group.GroupId,changes,next.Id).Id);
        check(db.Version(db.Get("Codex").Version!).Quotes["test"]==quote,"removing quote in pool does not drop saved quote");

        using var http=new HttpClient(new Site());
        var client=new RemoteClient(http,_=>"Bearer example");
        var account=db.Bind("p","New API","https://example.invalid/v1","123456");
        check(db.Wallets().Accounts.Single().Available.Remote!.User=="****56" && db.Remote("p")!.User=="123456","mask user ID before returning wallet");
        var groups=await client.Groups(account,default);
        check(groups.Length==2 && groups[0].Factor==.12m,"authenticated group ratios and string decimal, skip auto/invalid");
        var tokens=await client.Tokens(account,groups,default);
        check(tokens.Length==3 && RemoteClient.MatchToken(tokens,"demo",null)==null,"duplicate aliases across pages require matching key");
        check(RemoteClient.MatchToken(tokens,"demo",RemoteClient.MaskKey("sk-abcd********1234"))==7 &&
            RemoteClient.MatchToken(tokens,"other",null)==9 && RemoteClient.MatchToken(tokens,"other","abcd…1234")==null,"prefix and suffix, unique alias, conflict rejected");
        check(!JsonSerializer.Serialize(tokens).Contains("********") && tokens[0].Mask=="abcd…1234","redact API key response");
        db.Link("p","local","base",true,tokenId:7);
        await using var clock=new FactorClock(db,time,client.Ratio);
        await clock.Check("p","local");
        var updated=db.Version(db.Get("Codex").Version!);
        check(updated.Factor==.12m && db.Links().Single().Remote=="fast","key follows current group instead of alias");
        await clock.Check("p","local");
        check(db.Get("Codex").Version==updated.Id,"unchanged ratio no additional version");
        db.Link("p","local","base",true,tokenId:7,tokenMask:"efgh…1234");
        await clock.Check("p","local");
        check(db.Links().Single().Status.Contains("掩码已变化") && db.Get("Codex").Version==updated.Id,"mask conflict retains current rate");
        db.SetGroupKey(group.GroupId,new("local","••••"));
        check(db.Links().Length==0,"new key invalidates previous remote key association");
        db.Link("p","local","unknown",true,tokenId:7,tokenMask:"efgh…1234");
        await clock.Check("p","local");
        check(db.Get("Codex").Version==updated.Id && db.Links().Single().Status.Contains("保留原价"),"unmatched group keeps previous edition");
        db.ClearFactor("p","local");
        check(db.Links().Length==0 && db.Get("Codex").Version==updated.Id,"stop sync without changing price");
        reject(()=>db.Link("p","local","base",true,tokenId:0),"reject invalid key association");
        db.Link("p","local","base",true);
        var stale=db.Links().Single();
        var sub=db.Bind("p","sub2api 账户","https://example.invalid",null);
        var sg=await client.Groups(sub,default);
        check(sg.Length==1 && sg[0].Factor==.3m && (await client.Query(sub,default)).Balance==8.2m,"sub2api account overrides base ratio and skips peak groups");
        var sk=await client.Tokens(sub,sg,default);
        db.Link("p","local","base",true,tokenId:sk.Single().Id);
        await clock.Check("p","local");
        db.Apply(stale,new("base",4),null);
        check(db.Version(db.Get("Codex").Version!).Factor==.3m && db.Links().Single().Remote=="custom","sub2api selected key and stale response isolation");

        time.Set("2026-12-02T13:01:30+08:00");
        db.Configure("WorkBuddy",Directory.CreateDirectory(Path.Combine(root,"pricing-source")).FullName,true,false,true);
        void Add(string id,string session,long input,long read,long output)
        {
            db.Commit(db.Get("WorkBuddy"),"demo",new(new(),[new(id,session,"test",db.Now,new(input,read,0,output),1000)],false,0),false,null);
        }
        long start=db.Now;
        Add("a","one",100,50,10);
        time.Step(600);
        Add("b","one",200,100,20);
        time.Step(30);
        Add("c","two",200,50,40);
        time.Step(90);
        var info=db.ReadMonitor("WorkBuddy",null);
        var first=info.Sessions.Single(s=>s.Started==start);
        check(first.Rate==50 && first.Tps==15 && first.AverageTps==15 && info.Sessions.Count(s=>s.Rate==25 && s.Tps==40)==1,"parallel session stats and original start time across branches");
        check(db.Branches("WorkBuddy").Where(b=>b.Session==first.Session).All(b=>b.Serial==first.Serial && b.Started==start) &&
            db.ReadMonitor("WorkBuddy",first.Session).Minutes.Count(x=>x!=null)==2,"session serial and selection shared with branch recalculation");
    }

    sealed class Site:HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            var path=req.RequestUri!.AbsolutePath;
            bool auth=true;
            if(req.Method!=HttpMethod.Get || req.Headers.Authorization?.ToString()!=(auth?"Bearer example":null) ||
                req.Headers.Contains("New-Api-User")!=(auth&&!path.StartsWith("/api/v1/")))throw new Exception("unexpected headers");
            var data=path switch
            {
                "/api/user/self/groups"=>"""{"success":true,"data":{"fast":{"ratio":"0.12"},"base":{"ratio":1},"auto":{"ratio":"自动"},"zero":{"ratio":0}}}""",
                "/api/token/" when req.RequestUri.Query.StartsWith("?p=1&")=>"""{"success":true,"data":{"total":3,"items":[{"id":7,"key":"abcd********1234","name":"demo","group":"base","status":1}]}}""",
                "/api/token/"=>"""{"success":true,"data":{"total":3,"items":[{"id":8,"key":"efgh********1234","name":"demo","group":"fast"},{"id":9,"key":"efgh********7890","name":"other","group":"base"}]}}""",
                "/api/token/7"=>"""{"success":true,"data":{"id":7,"name":"demo","group":"fast","status":1}}""",
                "/api/v1/groups/available"=>"""{"code":0,"data":[{"id":3,"name":"custom","rate_multiplier":1.5},{"id":4,"name":"peak","peak_rate_enabled":true}]}""",
                "/api/v1/groups/rates"=>"""{"code":0,"data":{"3":0.3}}""",
                "/api/v1/keys"=>"""{"code":0,"data":{"items":[{"id":13,"name":"sub","status":"active","group_id":3}]}}""",
                "/api/v1/keys/13"=>"""{"code":0,"data":{"id":13,"name":"sub","status":"active","group_id":3}}""",
                "/api/v1/auth/me"=>"""{"code":0,"data":{"balance":8.2}}""",
                _=>throw new Exception("unexpected endpoint")
            };
            return Task.FromResult(new HttpResponseMessage {Content=new StringContent(data)});
        }
    }
}
