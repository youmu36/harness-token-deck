using Deck;
using static WalletCases;

static class WalletTransitionChecks
{
    public static void Run(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        var (input,expected)=Case("W04");
        var time=new ManualClock();
        time.Step(input.Number("t")/1000d-2);
        var folder=Scenario.Folder(root,"period-boundary");
        string source="Codex";
        using var db=new Ledger(folder,time);
        db.Configure(source,Scenario.Folder(root,"boundary-source"),true,false,true);
        db.Create(new("p","P","USD"),input.Money("localOpening"));
        db.Create(new("q","Q","USD"),10);
        db.Model("m","待分组",new("USD",1000,new(1,1,1,1)));
        var p=db.Publish("p","a",1,["m"]);
        var q=db.Publish("q","b",1,["m"]);
        db.Switch(source,p.Id);
        time.Step(2);
        var local=db.Period("p");
        void Add(int i)
        {
            var row=input.GetProperty("live")[i];
            db.Live(source,new("event"+i,"s","m",row.Number("at"),new((long)(row.Money("amount")*1000),0,0,0)));
        }
        Add(0);
        var candidate=db.Stage("p",input.Money("remoteBalance"));
        check(candidate.MaskedAccount=="*2" && !Ledger.Pack(candidate).Contains("\"42\""),
            "preview masks short user IDs and does not carry raw account or credential data");
        WalletPreview Preview()=>db.PreviewUpgrade(new("p",candidate.Revision,candidate.CandidateId,new("skip"),new("skip")));
        var a=Preview();var b=Preview();
        var command=new ConfirmInput(a.PreviewId,"commit");
        check(db.Remote("p")==null && db.WalletOf("p").Balance==27,"login does not switch before confirmation");
        db.Run("CREATE TEMP TRIGGER fail_switch BEFORE INSERT ON wallet_baseline BEGIN SELECT RAISE(ABORT,'rollback'); END");
        reject(()=>db.ConfirmWallet(command),"failed switch rolls back binding, period and opening");
        check(db.Period("p").Id==local.Id && db.Remote("p")==null,"old period still active");
        db.Run("DROP TRIGGER fail_switch");
        var result=db.ConfirmWallet(command);
        reject(()=>db.ConfirmWallet(new(b.PreviewId,"stale")),"parallel old preview rejected");
        check(db.ConfirmWallet(command)==result,"lost confirmation response replays receipt");
        reject(()=>db.ConfirmWallet(new(b.PreviewId,"commit")),"command cannot identify two previews");
        time.Step(.001);Add(1);
        time.Step(490);db.Scan();db.Flush();
        var branch=(long)db.One("SELECT branch FROM facts LIMIT 1")!;
        check(db.Period("p",local.Id).Data.Frozen?.Balance==expected.Money("frozenLocalBalance") &&
            db.Wallets().Accounts.Single(x=>x.Provider.Id=="p").Available.Amount==expected.Money("remoteBalance") &&
            db.Rows("SELECT amount FROM facts").Sum(r=>decimal.Parse((string)r[0]!))==expected.Money("estimate") &&
            db.Movements("p").Count(m=>m.Period==local.Id)==expected.Number("oldPostings") &&
            db.Movements("p").Count(m=>m.Period==result.PeriodId)==expected.Number("remoteLocalPostings"),"W04 T belongs to closing local period, T+1 estimate only");
        var stale=db.Preview(new(source,q.Id,[branch]));
        db.Adjust("q",10,11);
        reject(()=>db.Confirm(stale.Id),"repricing rejects stale destination wallet revision");
        var toLocal=db.Preview(new(source,q.Id,[branch]));
        check(toLocal.Impacts.Sum(x=>x.WalletDelta)==-5,"remote to local preview uses eligible destination");
        db.Confirm(toLocal.Id);
        var toRemote=db.Preview(new(source,p.Id,[branch]));
        check(toRemote.Impacts.Sum(x=>x.WalletDelta)==5,"local to remote preview refunds local cost only");
        db.Confirm(toRemote.Id);
        check(db.WalletOf("q").Balance==11 && db.WalletOf("p").Balance==27,"cross-provider reprice leaves frozen wallet intact");
        var first=db.Remote("p")!;
        db.RevokeIfCurrent(first);
        reject(()=>db.Adjust("p",27,25),"lost login cannot restore local adjustments");
        time.Step(2);
        check(db.Upgrade("p",78,2).PeriodId==result.PeriodId,"same verified account keeps baseline");
        time.Step(1);
        var changed=db.Upgrade("p",33,0,"123");
        db.Observe(first,new(db.Now+10,999));
        check(changed.PeriodId!=result.PeriodId && db.Remote("p")!.Last!.Balance==33,"account switch ignores old callbacks");
        var backup=Path.Combine(root,"remote.deck");
        db.Backup(backup);
        var copy=Path.Combine(root,"restored-remote");
        Ledger.Restore(backup,copy);
        using var restored=new Ledger(copy,time);
        check(restored.Period("p").Remote && restored.Bindings().Length==0 && restored.BalanceValue("p").Amount==33,
            "restored wallet is offline with last remote reading");
        time.Step(1);
        var down=db.PreviewDowngrade("p",db.Period("p").Revision,null);
        db.ConfirmWallet(new(down.PreviewId,"down"));
        check(!db.Period("p").Remote && db.WalletOf("p").Balance==33,"confirmed downgrade starts from last verified balance");
        db.Live(source,new("late","s","m",input.Number("t")-1,new(1000,0,0,0)));
        check(db.WalletOf("p").Balance==33,"late frozen-period request only changes usage");
        time.Step(1);
        var old=db.Stage("p");
        var preview=db.PreviewUpgrade(new("p",old.Revision,old.CandidateId,new("skip"),new("skip")));
        time.Step(301);
        reject(()=>db.ConfirmWallet(new(preview.PreviewId,"expired")),"expired preview cannot switch wallets");
    }
}
