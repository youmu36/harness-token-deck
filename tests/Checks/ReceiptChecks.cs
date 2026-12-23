using Deck;
using System.Text.Json;

static class ReceiptChecks
{
    sealed class Http(Func<HttpRequestMessage,object> respond):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var result=respond(request);
            return Task.FromResult(new HttpResponseMessage { Content=new StringContent(JsonSerializer.Serialize(result)) });
        }
    }
    public static async Task Run(string path,ManualClock time,Action<bool,string> check,Action<Action,string> reject)
    {
        time.Set("2026-12-18T14:00:00+08:00");
        using var db=new Ledger(path,time);
        db.Create(new("n","New","USD"));
        var b=db.Bind("n","New API","https://example.invalid","5");
        var from=db.Now;
        db.Observe(b,new(from,10,0,1000));
        time.Step(60);
        var next=new Reading(db.Now,14.70m,.30m,1000);
        using var site=new HttpClient(new Http(req=>
        {
            if(req.Headers.Authorization==null || req.Headers.GetValues("New-Api-User").Single()!="5" ||
                req.RequestUri!.AbsolutePath!="/api/user/topup/self")throw new Exception("unexpected receipt access");
            var items=new[]{"epay","creem","stripe","waffo","waffo_pancake","stripe"}.Select((p,i)=>
                new{id=i+1,status="success",user_id=5,trade_no="test-"+i,payment_provider=p,
                    amount=i==5?0:i==1?3000:2, money=0.35m,complete_time=from/1000+5+i*30}).ToArray();
            return new{success=true,data=new{items,total=items.Length,page=1}};
        }));
        var api=new RemoteClient(site,_=>"test");
        var batch=await api.Deposits(b,next,from,default);
        var all=await api.Deposits(b,next with {At=from+300000},from,default);
        check(all.Items.Select(i=>i.Amount).SequenceEqual([2m,3m,.35m,2m,2m]),"provider-specific credit units, subscription mirror excluded");
        db.Observe(b,next,batch);
        check(db.WalletOf("n").Balance==5 && db.Movements("n").Length==2 && db.Remote("n")!.Period!.Debit==.30m,"two verified orders and simultaneous consumption");
        check(db.Wallets().Accounts.Single().Paid.Count==0,"New API credit amounts alone do not imply a payment");
        time.Step(2);
        db.Observe(b,next with {At=db.Now},batch);
        check(db.Movements("n").Length==2 && db.Diary("n",0,default,true).Single() is {Income:5,Expense.Amount:.3m},"repeated receipt page is idempotent and preserves debit");
        var e=db.Observations("n").Single(x=>x.Observation.Net==2).Observation;
        db.Annotate(e.Id,new("混合",1.1m,3,"CNY"),1.25m,e.Revision);
        check(db.WalletOf("n") is {Balance:4.25m,Gift:.15m} && db.Wallets().Accounts.Single().Paid["CNY"]==3 &&
            db.Remote("n")!.Last!.Balance==14.70m && db.Diary("n",0,default,true).Single().Income==4.1m,"remote correction applies delta once and preserves observation and paid currency");
        reject(()=>db.Annotate(e.Id,new("充值"),3,e.Revision),"concurrent receipt correction rejected");
        time.Step(10);long after=db.Now;
        db.Observe(b,new(after,19.70m,.30m,1000));
        time.Step(15);
        var late=new ReceiptBatch("5",[new("new:late1",after-5000,2,"明细"),new("new:late2",after-2000,3,"明细")],"OK");
        db.Observe(b,new(db.Now,19.70m,.30m,1000),late);
        check(db.Movements("n").Length==4 && db.WalletOf("n").Balance==9.25m,"late split replaces unconfirmed estimate without double credit");
        db.Fund("manual","n",.25m,0,null,null);time.Step(5);
        db.Observe(b,new(db.Now,19.95m,.30m,1000),new("5",[new("new:tiny",db.Now-2000,.25m,"明细")],"OK"));
        check(db.PendingFunds("n",0).Single().Observation.Net==.25m && db.WalletOf("n").Balance==9.5m,"verified sub-unit amount matches hand entry and awaits review");
        db.Annotate(db.PendingFunds("n",0).Single().Observation.Id,new("关联",Link:"manual"));
        check(db.WalletOf("n").Balance==9.5m,"link doesn't re-credit");
        var sub=await SubAccount(db,time,check,reject);
        await Reconcile(db,time,b,sub,check);
    }

    static async Task<Binding> SubAccount(Ledger db,ManualClock time,Action<bool,string> check,Action<Action,string> reject)
    {
        db.Create(new("s","Sub","USD"));
        var sub=db.Bind("s","sub2api 账户","https://other.invalid",null);
        int renewed=0,signed=0;
        bool captcha=false,otp=false;
        int owner=8;
        var timestamp=time.GetUtcNow();
        using var web=new HttpClient(new Http(req=>
        {
            var route=req.RequestUri!.AbsolutePath;
            if(route.Contains("/auth/login"))signed++;
            if(route.Contains("/auth/refresh"))renewed++;
            if(route.Contains("/orders/") || route.EndsWith("history"))
                if(req.Headers.Authorization?.Parameter!="renewed")throw new Exception("incorrect grant");
            object data=route switch{
                "/api/v1/settings/public"=>new{turnstile_enabled=captcha},
                "/api/v1/auth/login" when otp=>new{requires_2fa=true,temp_token="one-shot"},
                "/api/v1/auth/login" or "/api/v1/auth/login/2fa"=>new{access_token="initial",refresh_token="temporary",expires_in=1,user=new{id=8}},
                "/api/v1/auth/refresh"=>new{access_token="renewed",refresh_token="rotated",expires_in=3600},
                "/api/v1/auth/me" when req.Headers.Authorization?.Parameter is "initial" or "renewed"=>new{id=owner,balance=10,total_recharged=50},
                "/api/v1/payment/orders/my"=>new{total=2,items=new[]{
                    new{id=1,user_id=8,order_type="balance",status="COMPLETED",amount=5m,bonus_amount=1,pay_amount=20,currency="CNY",completed_at=timestamp},
                    new{id=2,user_id=8,order_type="subscription",status="COMPLETED",amount=4m,bonus_amount=0,pay_amount=20,currency="CNY",completed_at=timestamp}}},
                "/api/v1/redeem/history"=>new{total=2,items=new[]{
                    new{id=3,used_by=8,type="balance",status="used",value=5m,used_at=timestamp},
                    new{id=4,used_by=8,type="balance",status="used",value=.25m,used_at=timestamp}}},
                _=>throw new Exception(route)};
            return new{code=0,data};
        }));
        string stored="";
        var client=new RemoteClient(web,_=>stored,saveGrant:(_,value)=>stored=value);
        stored=await client.SignIn(sub.Address,"sample@example.invalid","not-saved",()=>null,default);
        check(!stored.Contains("not-saved")&&!stored.Contains("example.invalid") && signed==1,"manual login stores neither password nor email");
        var readings=await Task.WhenAll(client.Query(sub,default),client.Query(sub,default));
        check(renewed==1 && readings.All(r=>r.AccountId==8 && r.Recharged==null),"single refresh and rotated grant reused");
        var deposits=await client.Deposits(sub,readings[0] with {At=db.Now},db.Now-60000,default);
        check(deposits.Items.Length==2 && deposits.Items.Sum(d=>d.Amount)==5.25m,"sub2api order/redeem collision and subscription excluded");
        db.Observe(sub,new(db.Now-60000,10,AccountId:8,Recharged:20));
        db.Observe(sub,new(db.Now,15.25m,AccountId:8,Recharged:25.25m),deposits);
        check(db.WalletOf("s") is {Credit:4.25m,Gift:1} && db.Wallets().Accounts.Single(a=>a.Provider.Id=="s").Paid["CNY"]==20,"bonus already included, pay_amount and actual currency retained");
        captcha=true;
        try{await client.SignIn(sub.Address,"sample@example.invalid","not-saved",()=>null,default);throw new Exception("captcha guard");}
        catch(InvalidDataException){check(signed==1,"challenge site receives no automated login");}
        captcha=false;owner=9;
        try{await client.SignIn(sub.Address,"sample@example.invalid","not-saved",()=>null,default);throw new Exception("wrong owner");}
        catch(InvalidDataException){check(signed==2,"sign-in refuses a different account from the profile endpoint");}
        owner=8;otp=true;
        stored=await client.SignIn(sub.Address,"sample@example.invalid","not-saved",()=>"123456",default);
        var saved=stored;
        check(signed==4 && !stored.Contains("one-shot") && !stored.Contains("123456"),"second factor handled without retaining one-time credentials");
        owner=9;
        try{await client.Query(sub,default);throw new Exception("rotated owner");}
        catch(InvalidDataException){check(renewed==2 && stored==saved,"renewal verifies account before persisting an updated grant");}
        time.Step(10);
        db.Observe(sub,new(db.Now,15.5m,AccountId:8,Recharged:25.50m));
        check(db.WalletOf("s").Balance==5.50m,"comparable cumulative increase is not rounded");
        time.Step(5);
        reject(()=>db.Observe(sub,new(db.Now,999,AccountId:10)),"sub2api identity mismatch");
        return sub;
    }

    static async Task Reconcile(Ledger db,ManualClock time,Binding b,Binding sub,Action<bool,string> check)
    {
        int attempts=0;
        await using var timer=new BalanceClock(db,time,(_,_)=>Task.FromResult(new Reading(0,22.95m,.30m,1000)),
            (_,_,_,_)=>{attempts++;throw new HttpRequestException("unavailable",null,System.Net.HttpStatusCode.Forbidden);});
        await timer.Refresh("n");
        check(attempts==1 && db.Remote("n") is {Last.Balance:22.95m,Stale:false} && db.WalletOf("n").Balance==12.5m,"order permission failure preserves binding and rounded balance fallback");
        time.Step(5);await timer.Refresh("n");
        check(attempts==1,"quiet balance checks don't poll orders");
        time.Step(5);await timer.Refresh("n",true);
        check(attempts==2,"manual check requests details without a new balance delta");
        time.Step(5);
        db.Fund("aggregate","n",5,0,null,null);time.Step(10);
        db.Observe(b,new(db.Now,27.95m,.30m,1000),new("5",[new("x",db.Now-3000,2,"订单"),new("y",db.Now-2000,3,"订单")],"ok"));
        check(db.PendingFunds("n",0).Length==2 && db.WalletOf("n").Balance==17.5m,"manual aggregate and two remote orders do not double credit");
        time.Step(5);db.Observe(b,new(db.Now,33.95m,.3m,1000));
        var prior=db.Observations("n").First().Observation;
        db.Annotate(prior.Id,new("赠送"));
        var verified=new ReceiptBatch("5",[new("z",db.Now-1000,6,"订单")],"ok");
        time.Step(5);db.Observe(b,new(db.Now,33.95m,.3m,1000),verified);
        check(db.Observations("n").Single(r=>r.Observation.Id==prior.Id) is {Mark.Kind:"赠送",Observation.VerifiedAmount:6} &&
            db.WalletOf("n").Balance==23.5m,"late single proof retains an explicitly confirmed gift");
        time.Step(10);db.Observe(sub,new(db.Now,100,AccountId:8,Recharged:1));
        check(db.WalletOf("s").Balance==5.50m && db.Remote("s")!.Period==null,"counter reset establishes a new baseline");
        time.Step(5);
        db.Observe(b,new(db.Now,34.45m,.3m,1000),new("5",[new("ambiguous",db.Now-1000,.5m,"未知渠道",Review:true)],"ok"));
        check(db.PendingFunds("n",0).Length==3 && db.WalletOf("n").Balance==23.5m,"unknown payment channel is pending even below the inference threshold");
        time.Step(30);
        var voucher=new Deposit("redeem:9",db.Now-1000,7,"兑换");
        db.Observe(sub,new(db.Now,107,AccountId:8,Recharged:8),new("8",[voucher],"ok"));
        var initial=db.Wallets().Accounts.Single(a=>a.Provider.Id=="s");
        check(initial.Wallet.Balance==12.50m && initial.Paid["USD"]==.25m,"redeemed value does not imply cash payment");
        time.Step(2);
        var order=new Deposit("order:7",db.Now-1000,7,"订单与兑换同额同期",2,35,"CNY",OtherReference:voucher.Reference);
        db.Observe(sub,new(db.Now,107,AccountId:8,Recharged:8),new("8",[order],"ok"));
        time.Step(2);
        db.Observe(sub,new(db.Now,107,AccountId:8,Recharged:8),new("8",[order],"ok"));
        var enriched=db.Wallets().Accounts.Single(a=>a.Provider.Id=="s");
        check(enriched.Wallet is {Balance:12.50m,Gift:3} && enriched.Paid["CNY"]==55 && enriched.Paid["USD"]==.25m,
            "later matching order supplies bonus and paid currency once without re-crediting the code");
        time.Step(12);
        db.Observe(sub,new(db.Now,110,AccountId:8,Recharged:11),new("8",[new("order:12",db.Now,3,"订单")],"ok"));
        time.Step(6);
        db.Observe(sub,new(db.Now,110,AccountId:8,Recharged:11),new("8",[new("redeem:12",db.Now,3,"兑换")],"ok"));
        check(db.WalletOf("s").Balance==15.50m && db.PendingFunds("s",0).Single().Observation.Net==3,
            "separate order and redemption responses with no shared key cannot double credit");
        var replacement=db.Bind("n","New API","https://example.invalid","5");
        time.Step(5);db.Observe(replacement,new(db.Now,0,0,1000));
        time.Step(5);db.Observe(replacement,new(db.Now,6,0,1000),new("5",[new("z",db.Now,6,"订单")],"ok"));
        check(db.WalletOf("n").Balance==23.5m,"same site account and order cannot be credited again after rebind");
    }
}
