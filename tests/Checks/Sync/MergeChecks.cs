using System.Text.Json;
using Deck;
using static WalletCases;

static partial class SyncChecks
{
    static void Merge(Action<bool,string> check,Action<Action,string> reject)
    {
        var (updates,one)=Case("S01");
        static PublishedDay Usage(string device,long revision,Totals t,bool deleted=false)
        {
            var row=UsageNumbers.From("Codex","",false,t);
            return new(device,"gen",new("wallet","all","2026-12-27","usage",revision,0,480,true,deleted,deleted?[]:[row]));
        }
        var stream=updates.GetProperty("updates").EnumerateArray().Select(x=>Usage(x.GetProperty("device").GetString()!,
            (long)x.Money("rev"),new(){Input=(long)x.Money("tokens")})).ToArray();
        check(DayMerge.Combine(stream,[]).Tokens==one.Money("tokens") &&
            DayMerge.Combine(stream.Reverse(),[]).Tokens==one.Money("tokens"),"S01 duplicates and old versions cannot add a day twice");
        var empty=Usage("a",3,new(),true);
        check(DayMerge.Combine(stream.Prepend(empty),[]).Tokens==one.Money("afterRemovingADay"),"S01 explicit empty revision removes earlier day");
        reject(()=>DayMerge.Latest([stream[0],Usage("a",1,new(){Input=42})]),"equal revisions with different content conflict");

        var (speed,two)=Case("S02");
        var source=speed.GetProperty("rows").EnumerateArray().Select((x,index)=>
        {
            var t=new Totals{Count=1,Read=(long)x.Money("read"),Covered=(long)x.Money("covered"),Input=(long)x.Money("input"),
                Output=(long)x.Money("output"),Duration=(long)x.Money("millis"),Timed=(long)x.Money("output")};
            foreach(var pair in x.GetProperty("cost").EnumerateObject())t.Cost.Add(pair.Name,x.GetProperty("cost").Money(pair.Name));
            return Usage(index.ToString(),1,t);
        });
        var summary=DayMerge.Combine(source,[]);
        check(summary.Tokens==two.Money("tokens") && summary.HitPercent==two.Money("hitPercent") && summary.Tps==two.Money("tps") &&
            summary.Cost["USD"]==two.GetProperty("cost").Money("USD") && summary.Cost["CNY"]==two.GetProperty("cost").Money("CNY"),
            "S02 recompute weighted ratios and preserve decimal costs per unit");

        var (remote,three)=Case("S03");
        static PublishedDay Money(string device,bool local,decimal amount,bool full=true,decimal credit=0,decimal pending=0)
        {
            var money=new DayMoney("USD",credit,0,local?amount:0,pending,0,0,0,[],local?null:amount,0,0,full?"实扣":"部分实扣",full,0);
            return new(device,"gen",new("wallet","p","2026-12-27",local?"localDay":"remoteDay",1,full?10:20,480,true,false,[],money));
        }
        var state=new CloudWallet("wallet","p","站点","remote","USD",480,"cloud-account",0,99,80,null,false,false,[]);
        static decimal[] Values(JsonElement o,string name)=>o.GetProperty(name).EnumerateArray().Select(a=>decimal.Parse(a.GetString()!)).ToArray();
        var estimates=Values(remote,"estimates").Select((x,i)=>Usage(i.ToString(),1,new(){Cost=new(){{"USD",x}}}));
        var actual=Values(remote,"sameAccountFullDay").Select((x,i)=>Money(i.ToString(),false,x));
        var data=estimates.Concat(actual).Append(Money("extra",false,remote.Money("newerPartial"),full:false)).ToArray();
        var merged=DayMerge.Combine(data,[state]);
        check(merged.Estimate==three.Money("estimate") && merged.Actual==three.Money("actual") && merged.Difference==three.Money("difference") &&
            DayMerge.Combine(data.Reverse(),[state]).Actual==merged.Actual,"S03 one complete charge wins over newer partial and duplicate evidence");
        check(DayMerge.Combine(data.Append(Money("third",false,9)),[state]) is {Conflicts:1,Difference:null},
            "inconsistent full charges are disclosed, not combined");

        var topup=Money("A",false,5,true,10);
        var duplicate=Money("B",false,5,true,10);
        var conflicting=Money("B",false,5,true,20);
        check(DayMerge.Combine([topup,duplicate],[state]) is {Credit:10,Actual:5,PartialDays:1},
            "duplicate partial receipts count once without claiming full income coverage");
        check(DayMerge.Combine([topup,conflicting],[state]) is {CreditConflict:true,TotalCredit:null,Actual:5},
            "ambiguous income is withheld independently from agreed spending");
        var complete=conflicting with {Value=conflicting.Value with {Money=conflicting.Value.Money! with {IncomeComplete=true}}};
        check(DayMerge.Combine([topup,complete],[state]) is {Credit:20,CreditConflict:false,PartialDays:0},
            "full-day verified income supersedes a partial receipt, independently of charge coverage");
        var samples=new[]{state,state with {Balance=70,Alias="A"},state with {ObservedAt=50,Balance=60,Scale="1000"}};
        check(DayMerge.Combine([],samples) is {Balance:70,ObservedAt:99,Conflicts:0} &&
            DayMerge.Combine([],samples.Reverse().ToArray()).Balance==70,
            "equal timestamp balance samples converge without falling back to a stale scale or amount");
        check(DayMerge.Combine([],[state,state with {Scale="500000"}]) is {Balance:null,BalanceConflict:true},
            "simultaneous incompatible denominations still require review");

        check(DayMerge.Combine([],[state with {Scale="500000"},state with {Scale="500000.0",ObservedAt=101,Balance=65}])
            is {Balance:65,BalanceConflict:false},"decimal precision does not change the balance denomination");
        var paid=complete with {Value=complete.Value with {Money=complete.Value.Money! with {Paid=new(){{"CNY",60}}}}};
        check(DayMerge.Combine([complete,paid with {Device="C"}],[state]) is {CreditConflict:true,TotalCredit:null,Actual:5},
            "zero versus positive payments in two verified full-day records are a real discrepancy");

        var (local,four)=Case("S04");
        var localState=state with {Mode="local",AccountRef=null,Balance=null,Values=[new("base","opening",local.Money("opening"),[])]};
        var income=Values(local,"credit");var pending=Values(local,"pendingAlreadyInSpent");
        var all=Values(local,"spent").Select((x,i)=>Money(i.ToString(),true,x,true,income[i],pending[i]));
        var balance=DayMerge.Combine(all,[localState,localState]);
        check(balance.Balance==four.Money("balance") && balance.PostedSpend==four.Money("postedSpend") &&
            balance.Pending==four.Money("pending"),"S04 one shared opening and pending debits already deducted");

        var (corrections,five)=Case("S05");
        SharedValue root=new("root","pastSpent",corrections.Money("base"),[]);
        SharedValue[] Changes(string key)=>[root,..Values(corrections,key).Select((x,i)=>new SharedValue(i.ToString(),"pastSpent",x,["root"]))];
        var same=SharedMerge.Resolve("w","pastSpent",Changes("sameTargets"));
        var conflict=SharedMerge.Resolve("w","pastSpent",Changes("conflictingTargets").Reverse());
        check(same.Conflict==null && same.Value?.Amount==five.Money("sameResult") &&
            (conflict.Conflict!=null)==five.GetProperty("conflictVisible").GetBoolean() &&
            conflict.Value?.Amount==five.Money("lastCommonBeforeResolution"),"S05 concurrent identical targets merge, unequal proposals retain common base");
        var resolved=SharedMerge.Resolve("w","pastSpent",Changes("conflictingTargets").Append(new("merged","pastSpent",128,["0","1"])));
        check(resolved.Conflict==null && resolved.Value?.Amount==128,"conflict resolution joins both parents");
    }
}
