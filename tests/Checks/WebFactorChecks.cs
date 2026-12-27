using Deck;
using System.Text.Json;

static class WebFactorChecks
{
    public static void Run(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        const string site="https://keys.invalid";
        const string api=site+"/api/v1/";
        const string keys=api+"keys";
        check(Ledger.Site("sub2api",site+"/keys/")==site && Ledger.Site("sub2api 账户",site+"/keys")==site,
            "sub2api /keys also accepts root and trailing slash");
        reject(()=>Ledger.Site("sub2api",site+"/keys?x=1"),"no URL parameters");
        reject(()=>Ledger.Site("New API",site+"/keys"),"no sub2api route on another protocol");
        var parser=new SubKeys(site,null);
        check(!parser.Accepts("https://keys.invalid.other/api/v1/keys") && !parser.Accepts(api+"auth/login")
            && !parser.Accepts(api+"payment/orders/my") && !parser.Accepts("http://keys.invalid/api/v1/keys") &&
            !parser.Accepts("https://keys.invalid:88/api/v1/keys"),"only exact HTTPS origin and price responses");
        static JsonElement Result(object data)=>JsonSerializer.SerializeToElement(new{code=0,data});
        static JsonElement Page(int page,int id,int owner)=>Result(new{total=2,page,items=new[]{
            new{id,user_id=owner,name="same",key="sk-abcd-private-1234",group_id=page,status="active",group=new{id=page}}}});
        check(!parser.Accepts(keys+"?page=1&page_size=100&status=active&sort_by=created_at&sort_order=desc") &&
            !parser.Accepts(keys+"?group_id=7") && !parser.Accepts(keys+"?search=name") &&
            parser.Accepts(keys+"?page=1&page_size=100"),"exclude sidebar checks and filtered lists");
        var rates=Result(new Dictionary<string,object>{{"1","0.255"},{"2",0.01m}});
        var groups=Result(new object[]{
            new{id=1,name="custom",rate_multiplier=3.5},
            new{id=2,name="variable",rate_multiplier=2,peak_rate_enabled=true},
            new{id=3,name="base",rate_multiplier="0.8"},
            new{id=4,name="subscription",rate_multiplier=1,subscription_type="subscription"}});
        check(parser.Add(keys+"?page=1",Page(1,10,42))==null && parser.NextPage==2 &&
            parser.Add(api+"groups/rates",rates)==null && parser.Add(keys+"?page=2",Page(2,11,42))==null,
            "sub2api waits for every page and both group responses");
        var prices=parser.Add(api+"groups/available",groups)!;
        check(prices.Owner=="42" && prices.Groups.Length==2 && prices.Groups[1].Factor==.8m &&
            prices.Tokens.Single()==new SiteToken(10,"same","abcd…1234","custom") && !JsonSerializer.Serialize(prices).Contains("private"),
            "active fixed rates only, discard raw secrets");
        var stale=new SubKeys(site,"42");
        reject(()=>stale.Add(keys,Page(1,10,43)),"different owner cannot supply rates");
        var mixed=new SubKeys(site,null);
        mixed.Add(keys,Page(1,10,42));
        reject(()=>mixed.Add(keys,Page(2,11,43)),"reject mixed accounts across pages");
        var repeated=new SubKeys(site,null);
        repeated.Add(keys,Page(1,10,42));
        reject(()=>repeated.Add(keys,Page(2,10,42)),"reject repeated key across pages");
        reject(()=>new SubKeys(site,null).Add(keys+"?page=2",Page(1,10,42)),"wrong response page for this request");
        var changed=new SubKeys(site,null);
        changed.Add(keys,Page(1,10,42));
        reject(()=>changed.Add(keys,Result(new{total=1,page=2,items=Array.Empty<object>()})),"reject changing total");
        reject(()=>new SubKeys(site,null).Add(keys,Result(new{total=2001,page=1})),"keep bounded alias loads");
        var one=new SubKeys(site,"42",10);
        check(!one.Accepts(keys) && !one.Accepts(keys+"/11") && one.Accepts(keys+"/10"),"detail cannot accept a list or a different id");
        static JsonElement Detail(int id,int owner)=>Result(new{id,user_id=owner,name="same",key="sk-abcd-private-1234",status="active",group_id=1});
        reject(()=>new SubKeys(site,"42",10).Add(keys+"/10",Detail(11,42)),"reject mismatched key id");
        reject(()=>new SubKeys(site,"42",10).Add(keys+"/10",Detail(10,43)),"reject mismatched owner of a single key");
        one.Add(keys+"/10",Detail(10,42));
        one.Add(api+"groups/available",groups);
        var detail=one.Add(api+"groups/rates",rates)!;
        check(detail.Tokens.Single()==prices.Tokens.Single() && one.NextPage==0,"same verified masked token without a page load");
        var time=new ManualClock();time.Set("2026-12-20T12:00:00+08:00");
        using var db=new Ledger(Path.Combine(root,"source"),time);
        db.Create(new("p","Supplier","USD"));
        reject(()=>db.StageWallet(db.PrepareBinding("p","sub2api",site,null),new(db.Now,37)),
            "a sub2api model API key cannot start a new wallet authorization");
        reject(()=>db.StageWallet(db.PrepareBinding("p","sub2api 账户",site,null),new(db.Now,37)),
            "account login requires a verified numeric sub2api owner");
        var balance=db.Bind("p","sub2api",site,null);
        db.Observe(balance,new(db.Now,37m));
        var original=db.Remote("p");
        var v=db.Publish("p","group",1,[]);
        db.SetGroupKey(v.GroupId,new("dummy","abcd…1234"));
        var account=new Binding(Ledger.Id(),"p",Ledger.WebKind,site,"42","USD");
        reject(()=>db.SetWebAccount("p",null,account with {Address="https://other.invalid"}),"web and balance origins must match");
        db.SetWebAccount("p",null,account);
        check(db.FactorSite("p")==account && db.Bindings().Single()==original && db.Wallets().Accounts.Single().Available.WebSite==site,
            "web authorization leaves API key, balance baseline and scheduler alone");
        reject(()=>db.CredentialFile(account),"web profile is never a bearer credential");
        var link=new FactorLink("p","group",account.Id,"custom",true,TokenId:10,TokenMask:"abcd…1234");
        var rate=prices.Ratio(account,link);
        check(detail.Ratio(account,link)==rate,"single-key lookup yields the same override");
        check(rate==new SiteRatio("custom",.255m,1),"account override wins over site multiplier");
        reject(()=>prices.Ratio(account,link with {TokenMask="abcd…zzzz"}),"different mask rejected");
        db.LinkToken(db.Target("p",v.GroupId),10,link.TokenMask,rate,true,true);
        var old=db.Links().Single();
        check(db.CanMatch && db.Version(v.Id).Factor==1 && old.VerifiedFactor==.255m,"web link enables matching and leaves history intact");
        var renewal=account with {Id=Ledger.Id()};
        db.SetWebAccount("p",account,renewal);
        db.Apply(old,new("changed",9,2),null);
        check(db.Links().Single() is {Remote:"custom",VerifiedFactor:.255m,Enabled:true} next && next.Binding==renewal.Id,
            "same-owner login retains link, old response ignored");
        var backup=Path.Combine(root,"without-profile.deck");
        db.Backup(backup);
        Ledger.Restore(backup,Path.Combine(root,"restored"));
        using(var restored=new Ledger(Path.Combine(root,"restored")))
            check(restored.WebAccount("p")==null && restored.Links().Length==0,"no web authorization in backups");
        void Authorize(long user)
        {
            time.Step(1);
            var proposal=db.PrepareBinding("p","sub2api 账户",site,null);
            var candidate=db.StageWallet(proposal,new(db.Now,37,AccountId:user));
            var draft=db.PreviewUpgrade(new("p",candidate.Revision,candidate.CandidateId,new("skip"),new("skip")));
            db.ConfirmWallet(new(draft.PreviewId,Ledger.Id()));
        }
        Authorize(42);
        check(db.WebAccount("p")==null && db.FactorSite("p").Id==db.Remote("p")?.Id &&
            db.Links().Single().Binding==db.Remote("p")?.Id && db.CanMatch,"unified login migrates a matching legacy rate profile");
        Authorize(42);
        check(db.Links().Single().Binding==db.Remote("p")?.Id && db.CanMatch,"same-owner renewal carries verified links forward");
        Authorize(43);
        check(!db.CanMatch && db.Links().Length==0,"replacing account drops prior factor links");
        db.Unbind("p");
        db.SetWebAccount("p",null,renewal);
        db.Unbind("p");
        check(db.WebAccount("p")==null && db.Remote("p")==null,"one removal clears all authorizations");
        db.SetWebAccount("p",null,renewal);
        db.ChangeState("p",null,"archived");
        check(db.WebAccount("p")==null,"archiving supplier removes web ownership");
    }
}
