using Deck;
using System.Net;

static class ModelImportChecks
{
    public static async Task Run(string root, ManualClock clock, Action<bool,string> check, Action<Action,string> reject)
    {
        var handler=new CatalogHandler();
        using var http=new HttpClient(handler);
        int credentials=0;
        var client=new RemoteClient(http,_=>{ credentials++;return "sample"; });
        var address=RemoteClient.PublicPrices("https://demo.invalid/store/pricing/");
        reject(()=>RemoteClient.PublicPrices("http://demo.invalid"),"refuse non-HTTPS catalog");
        reject(()=>RemoteClient.PublicPrices("https://demo.invalid/?x=1"),"do not forward pasted query parameters");
        reject(()=>RemoteClient.PublicPrices("https://test@demo.invalid/pricing"),"do not forward user info");
        check(new[]{"","/","/api","/v1","/pricing","/api/pricing"}.All(end=>
            RemoteClient.PublicPrices("https://demo.invalid"+end).Address=="https://demo.invalid/"),"normalize home, price and API addresses");
        var catalog=await client.ModelPrices(address,default);
        check(handler.Paths.SequenceEqual(["/store/api/status","/store/api/pricing"]) && credentials==0 &&
            handler.Authorized==0 && handler.Identified==0,"public paths preserve prefix with no credentials");
        check(catalog.Models.Single(x=>x.Name=="gpt-test").Prices==new Rates(2,.2m,0,10) &&
            catalog.Models.Single(x=>x.Name=="claude-demo").Prices==new Rates(3,.3m,3.75m,15),"New API exact four prices without group factor");
        check(catalog.Invalid==1 && catalog.Models.Count(x=>x.Name=="gpt-test")==1 &&
            catalog.Models.Where(x=>x.Name is "per-call" or "tier" or "duplicate" or "bad" or "missing").All(x=>x.Prices==null),
            "skip invalid, conflicting or unsupported model pricing");
        var path=Path.Combine(root,"manual-import");
        using(var db=new Ledger(path,clock))
        {
            db.Create(new("p","Example","USD"),100);
            db.Category(null,"自定义");
            db.Model("claude-demo","自定义",null);
            db.Model("old","自定义",new("USD",1000000,new(8,.12m,.32m,9),Threshold:200000,Above:new(12,1,2,15)));
            db.Model("final","待分组",new("USD",1000000,new(9,1,1,1),Final:true));
            db.Model("yuan","待分组",new("CNY",1000000,new(9,1,1,1)));
            var group=db.Publish("p","main",.12m,["old"]);
            var plan=db.PreviewPrices(address,catalog);
            int Index(string name)=>Array.FindIndex(plan.Rows,r=>r.Name==name);
            check(plan.Rows[Index("old")] is {Status:"更新",After:{Threshold:200000,Prices:{Input:2,Read:.12m,Write:.32m}}} &&
                plan.Rows[Index("final")].Status=="跳过" && plan.Rows[Index("yuan")].Status=="跳过" &&
                db.One("SELECT 1 FROM models WHERE name='gpt-test'")==null,"preview retains local rules and never writes");
            reject(()=>db.ImportPrices(plan,[Index("tier")]),"unsupported price cannot be selected");
            check(db.ImportPrices(plan,[Index("gpt-test"),Index("no-cache"),Index("claude-demo")]) is {Added:2,Filled:1,Updated:0} &&
                (string)db.One("SELECT category FROM models WHERE name='claude-demo'")! == "自定义" &&
                (string)db.One("SELECT category FROM models WHERE name='gpt-test'")! == "OpenAI","selected automatic category, preserve existing category");
            Quote QuoteOf(string name)=>Ledger.Unpack<Quote>(db.One("SELECT quote FROM models WHERE name=$0",name));
            check(QuoteOf("old").Prices.Input==8 && QuoteOf("no-cache").Prices is {Read:null,Write:0} &&
                QuoteOf("gpt-test") is {Final:false,Unit:1000000,Prices:{Input:2,Output:10}},"selected import keeps old prices and separates unknown hit from zero creation");
            check(!db.PreviewPrices(address,catalog).Rows.Any(r=>r.Safe),"repeat preview has no additions");
            reject(()=>db.ImportPrices(plan,[]),"empty selection never writes");
            db.ImportPrices(plan,[Index("old")]);
            check(QuoteOf("old") is {Threshold:200000,Prices:{Input:2,Read:.12m,Write:.32m}} &&
                db.Version(group.Id).Quotes["old"].Prices.Input==8 && db.WalletOf("p").Balance==100,
                "selective override preserves advanced rules and leaves existing groups untouched");
            var next=db.Publish("p","normal",.12m,["gpt-test"]);
            check(db.Compare(next.Id,"gpt-test",new(1000000,0,0,0))==.24m && QuoteOf("gpt-test").Prices.Input==2,
                "2 USD per million times .12 exactly once at billing");
            var stale=db.PreviewPrices(address,new([new("first",new(1,1,1,1)),new("second",new(1,1,1,1))],0));
            db.Model("second","待分组",null);
            reject(()=>db.ImportPrices(stale,[0,1]),"reject stale preview");
            check(db.One("SELECT 1 FROM models WHERE name='first'")==null,"batch rollback preserves original pool");
            var b=db.Bind("p","New API","https://demo.invalid","123");
            var privateList=await client.ModelPrices(b,default);
            check(credentials==1 && handler.Authorized==1 && handler.Identified==1 &&
                privateList.Models.First().Prices?.Input==4,"bound New API uses site-specific quota scale");
            var privatePlan=db.PreviewPrices(b,privateList);
            var sub=db.Bind("p","sub2api 账户","https://demo.invalid",null);
            reject(()=>db.ImportPrices(privatePlan,[0]),"changed account invalidates pending import");
            var subList=await client.ModelPrices(sub,default);
            check(handler.Paths.Last()=="/api/v1/channels/available" && handler.Authorized==2 && handler.Identified==1 &&
                subList.Models.First().Prices==new Rates(3,.3m,3.75m,15) &&
                subList.Models.Skip(1).All(x=>x.Prices==null),"sub2api per-token USD, no rate multiplier or unsupported intervals");
            var before=handler.Paths.Count;
            db.Scan();db.Catalog();db.Wallets();db.PublishedStats(new());db.Links();
            check(handler.Paths.Count==before && db.Links().Length==0,"local queries and scans never schedule model imports");
            try{await client.ModelPrices(address,new CancellationToken(true));throw new Exception("expected cancellation");}
            catch(OperationCanceledException){check(true,"manual price read cancellable");}
        }
        using var copy=new Ledger(path,clock);
        check(Ledger.Unpack<Quote>(copy.One("SELECT quote FROM models WHERE name='gpt-test'")).Prices.Input==2,
            "model prices persist without remote refresh");
    }
    sealed class CatalogHandler : HttpMessageHandler
    {
        public List<string> Paths=[];
        public int Authorized,Identified;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(req.Method!=HttpMethod.Get)throw new Exception("GET required");
            if(req.Headers.Authorization!=null)Authorized++;
            if(req.Headers.Contains("New-Api-User"))Identified++;
            var path=req.RequestUri!.AbsolutePath;
            Paths.Add(path);
            var json=path switch
            {
                "/store/api/status"=>"""{"success":true,"data":{"quota_per_unit":500000}}""",
                "/api/status"=>"""{"success":true,"data":{"quota_per_unit":250000}}""",
                "/store/api/pricing" or "/api/pricing"=>"""
                {"success":true,"group_ratio":{"fast":0.12},"data":[
                  {"model_name":"gpt-test","model_ratio":1,"completion_ratio":"5","cache_ratio":0.1,"create_cache_ratio":0,"quota_type":0},
                  {"model_name":"gpt-test","model_ratio":1,"completion_ratio":"5","cache_ratio":0.1,"create_cache_ratio":0,"quota_type":0},
                  {"model_name":"claude-demo","model_ratio":1.5,"completion_ratio":5,"cache_ratio":"0.1","create_cache_ratio":1.25,"quota_type":0},
                  {"model_name":"no-cache","model_ratio":1,"completion_ratio":2,"quota_type":0},
                  {"model_name":"per-call","quota_type":1,"model_price":1,"model_ratio":0,"completion_ratio":0},
                  {"model_name":"tier","quota_type":0,"billing_mode":"tiered_expr","model_ratio":0,"completion_ratio":0},
                  {"model_name":"bad","model_ratio":-1,"completion_ratio":1,"quota_type":0},
                  {"model_name":"missing","model_ratio":1,"quota_type":0},
                  {"model_name":"duplicate","model_ratio":1,"completion_ratio":5,"quota_type":0},
                  {"model_name":"duplicate","model_ratio":2,"completion_ratio":5,"quota_type":0},
                  {"model_name":"old","model_ratio":1,"completion_ratio":3,"quota_type":0},
                  {"model_name":"final","model_ratio":1,"completion_ratio":3,"quota_type":0},
                  {"model_name":"yuan","model_ratio":1,"completion_ratio":3,"quota_type":0},
                  {"model_name":"  "}
                ]}
                """,
                "/api/v1/channels/available"=>"""
                {"code":0,"data":[{"platforms":[{"groups":[{"rate_multiplier":0.2}],"supported_models":[
                  {"name":"claude-sub","pricing":{"billing_mode":"token","intervals":[],"input_price":3e-6,"output_price":0.000015,"cache_read_price":3e-7,"cache_write_price":3.75e-6}},
                  {"name":"special","pricing":{"billing_mode":"token","intervals":[{"min_tokens":0}]}},
                  {"name":"no-data","pricing":null}
                ]}]}]}
                """,
                _=>throw new Exception("unexpected endpoint")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(json)});
        }
    }
}
