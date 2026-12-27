using Deck;
using System.Text.Json;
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
            reject(()=>db.CreateGroups("p",[new("first",1),new("bad",-1)],[]),"invalid last row rolls back all new groups");
            reject(()=>db.CreateGroups("p",[new("first",1),new(" first ",2)],[]),"reject duplicate batch names");
            reject(()=>db.CreateGroups("p",[new("main",2)],[]),"batch cannot replace an existing price group");
            var batch=db.CreateGroups("p",[new("first",.4m),new("second",1)],new() {["old"]=group.Quotes["old"]});
            check(batch.Distinct().Count()==2 && db.Version(group.Id).Factor==.12m,"independent batch IDs and existing quote unchanged");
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
            var stale=db.PreviewPrices(address,new([new("first",new("USD",1000000,new(1,1,1,1))),new("second",new("USD",1000000,new(1,1,1,1)))],0));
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
            await Advanced(db,client,sub,handler,check,reject);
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
    static async Task Advanced(Ledger db,RemoteClient client,Binding sub,CatalogHandler handler,
        Action<bool,string> check,Action<Action,string> reject)
    {
        var prices=new Dictionary<string,string>
        {
            ["tiered"]="len <= 32000 ? tier('first',p*1+c*4+cr*.1) : (len <= 128000 ? tier('mid',p*2+c*6+cr*.2) : tier('last',p*3+c*9+cr*.3))",
            ["overnight"]="(tier(\"base\", p * 3 + c * 15)) * (hour(\"Asia/Shanghai\") >= 21 || hour(\"Asia/Shanghai\") < 6 ? 0.5 : 1)",
            ["combined"]="(len <= 200000 ? tier('normal',p*2+c*8) : tier('long',p*4+c*15)) * (hour('Asia/Shanghai') >= 20 ? 0.5 : 1)",
            ["weekend"]="(tier('base', p * 2 + c * 8)) * (weekday('Asia/Shanghai') == 6 ? .8 : 1) * (weekday('Asia/Shanghai') == 0 ? .8 : 1)",
            ["daily"]="hour('Asia/Shanghai') < 8 ? tier('early',p*.5+c*.75) : tier('day',p*2+c*5)",
            ["long-write"]="len <= 200000 ? tier('normal',p*3+c*15+cc*3.75+cc1h*6) : tier('long',p*6+c*22.5+cc*7.5+cc1h*12)",
            ["bad-zone"]="hour('UTC') < 8 ? tier('early',p*1+c*2) : tier('day',p*2+c*5)",
            ["bad-condition"]="len < 100 && c > 10 ? tier('low',p*1+c*2) : tier('high',p*3+c*4)",
            ["not-token"]="tier('request',fixed(.02))",
            ["partial"]="tier('base',p*1+c*3)+other(5)"
        };
        var json=JsonSerializer.SerializeToElement(new {success=true,data=prices.Select(x=>new
            {model_name=x.Key,quota_type=0,billing_mode="tiered_expr",billing_expr=x.Value})});
        var site=new SiteCatalogParser(default).NewApi(json,500000);
        Quote? Get(string name)=>site.Models.Single(m=>m.Name==name).Quote;
        check(Get("tiered") is {Threshold:32000,Above.Input:2,Additional:[{Threshold:128000,Prices.Input:3}]} &&
            Get("tiered")!.Cost(new(32000,0,0,0),1)==.032m && Get("tiered")!.Cost(new(128001,0,0,0),1)==.384003m,
            "New API multiple whole-input tiers, exact boundary and no quota scaling");
        check(Get("overnight") is {Peak.Output:7.5m,Prices.Read:3,Hours.Length:9} &&
            Get("overnight")!.Cost(new(1000000,0,0,0),1,359,true,1)==1.5m &&
            Get("overnight")!.Cost(new(1000000,0,0,0),1,360,true,1)==3 &&
            Get("weekend") is {Peak.Input:1.6m,Weekdays:[6,7]} && Get("daily") is {Peak.Input:.5m,Prices.Input:2},
            "New API time rules preserve overnight, weekend and alternate prices");
        check(Get("combined") is {PeakFactor:.5m,Threshold:200000} &&
            Get("combined")!.Cost(new(300000,0,0,0),.5m,1200,true,1)==.3m &&
            Get("combined")!.Cost(new(300000,0,0,0),.5m,1199,true,1)==.6m,
            "scheduled pricing scales the matching tier before applying the group rate");
        check(site.Models.Count(m=>m.Quote==null)==4,"unsupported conditions, invalid zones and per-call formulas never become free");
        var plan=db.PreviewPrices(sub,site);
        check(plan.Rows.Single(r=>r.Name=="long-write") is {Review:true,Safe:false,Selectable:true,After.Above.Write:7.5m},"separate long-lived writes require explicit review of standard prices");
        db.ImportPrices(plan,plan.Rows.Select((r,i)=>r.Selectable?i:-1).Where(i=>i!=-1).ToArray());
        check(db.PreviewPrices(sub,site).Rows.Count(r=>r.Status=="相同")==6,"repeated advanced imports compare full schedules by value");
        var group=db.Publish("p","advanced",.5m,["tiered","overnight"]);
        check(group.Quotes["tiered"].Cost(new(40000,0,0,0),group.Factor)==.04m,"imported tier enters a group with exactly one multiplier");

        handler.Pages=true;
        var subCatalog=await client.ModelPrices(sub,default);
        check(handler.Paths.Last()=="/api/v1/channels/available" && handler.LastQuery=="?page=2&page_size=1",
            "sub2api page metadata fetches remaining channels");
        var glm=db.PreviewPrices(sub,subCatalog);
        var row=glm.Rows.Single(r=>r.Name=="glm-5");
        check(row is {Company:"智谱",Category:"智谱",After:{Threshold:64000,Prices.Input:1.123456m,Above.Output:8}} &&
            row.After.Cost(new(64000,0,0,0),1)==.071901184m && row.After.Cost(new(64001,0,0,0),1)==.128002m,
            "GLM intervals with no base and a duplicate unpriced channel retain precision");
        check(glm.Rows.Single(r=>r.Name=="z-ai/glm-4.7") is {Company:"智谱",After:{Prices.Input:2,Above.Input:5,Above.Output:9,Above.Read:.5m}},
            "sub2api named model inherits cache fields and honors interval multipliers");
        check(glm.Rows.Single(r=>r.Name=="glm-4.6") is {After:{StartMinute:1320,EndMinute:390,Peak.Input:1,Peak.Output:3}},
            "sub2api model-specific time pricing is separate from group peak rates");
        var conflict=glm.Rows.Select((r,i)=>(r,i)).Where(x=>x.r.Name=="glm-4-air").ToArray();
        check(conflict.Length==2 && conflict.All(x=>x.r.ChooseChannel && x.r.Selectable),"distinct GLM channel prices need a user choice");
        reject(()=>db.ImportPrices(glm,conflict.Select(x=>x.i).ToArray()),"two prices for one model cannot be submitted");
        check(db.ImportPrices(glm,[Array.IndexOf(glm.Rows,row),conflict[1].i]).Added==2 &&
            db.Publish("p","GLM",1,["glm-5"]).Quotes["glm-5"].Above?.Input==2,"user-selected GLM tiers persist");
    }

    sealed class CatalogHandler : HttpMessageHandler
    {
        public List<string> Paths=[];
        public int Authorized,Identified;
        public bool Pages;
        public string LastQuery="";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(req.Method!=HttpMethod.Get)throw new Exception("GET required");
            if(req.Headers.Authorization!=null)Authorized++;
            if(req.Headers.Contains("New-Api-User"))Identified++;
            var path=req.RequestUri!.AbsolutePath;
            Paths.Add(path);LastQuery=req.RequestUri.Query;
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
                "/api/v1/channels/available" when Pages && LastQuery==""=>"""
                {"code":0,"data":{"total":2,"page":1,"page_size":1,"items":[{"name":"A","platforms":[
                  {"platform":"openai","supported_models":[{"name":"GLM_5","pricing":null},
                  {"name":"glm-4-air","pricing":{"billing_mode":"token","input_price":1e-6,"output_price":2e-6}}]}]}]}}
                """,
                "/api/v1/channels/available" when Pages=>"""
                {"code":0,"data":{"total":2,"page":2,"page_size":1,"items":[{"name":"B","platforms":[
                  {"platform":"openai","groups":[{"rate_multiplier":0.1,"peak_rate_enabled":true}],"supported_models":[
                  {"name":"glm-4-air","pricing":{"billing_mode":"token","input_price":3e-6,"output_price":4e-6}},
                  {"name":"glm-5","pricing":{"billing_mode":"token","intervals":[
                    {"min_tokens":64000,"max_tokens":null,"input_price":2e-6,"output_price":8e-6,"cache_read_price":2e-7},
                    {"min_tokens":0,"max_tokens":64000,"input_price":"1.123456e-6","output_price":4e-6,"cache_read_price":1e-7}]}},
                  {"name":"z-ai/GLM-4.7","pricing":{"input_price":2e-6,"cache_read_price":5e-7,"output_price":6e-6,
                    "intervals":[{"min_tokens":200000,"input_multiplier":2.5,"output_price":9e-6}]}},
                  {"name":"glm-4.6","pricing":{"billing_mode":"token","input_price":2e-6,"output_price":6e-6,
                    "time_pricing":{"timezone":"Asia/Shanghai","periods":[{"start_time":"22:00","end_time":"06:30:00","multiplier":0.5}]}}}
                ]}]}]}}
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
