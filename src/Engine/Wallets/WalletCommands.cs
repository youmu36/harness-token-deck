using static Deck.Rules;
using System.Globalization;

namespace Deck;

public sealed partial class Ledger
{
    internal Wallet WalletOf(string id) => Find<Wallet>("wallets", id);
    void SaveWallet(string id,Wallet wallet,bool usage=false)
    {
        Run("UPDATE wallets SET data=$0 WHERE id=$1", Pack(wallet), id);
        Revise(id);
        if(!usage)RevisePolicy(id);
    }

    public void Create(Provider provider, decimal? opening = null, decimal credit = 0, decimal spent = 0) =>
        Write(()=>CreateCore(provider,opening,credit,spent));
    void CreateCore(Provider provider,decimal? opening,decimal credit,decimal spent)
    {
        Require(credit >= 0 && spent >= 0 && Name(provider.Id) == provider.Id);
        var p = new Provider(provider.Id, Name(provider.Name), Currency(provider.Currency), Website:Address(provider.Website), Api:Address(provider.Api));
        if (Run("INSERT OR IGNORE INTO providers VALUES($0,$1)", p.Id, Pack(p)) == 0) { Require(Find<Provider>("providers", p.Id) == p); return; }
        Run("INSERT INTO wallets VALUES($0,$1)", p.Id, Pack(new Wallet(opening ?? credit - spent, credit, spent)));
        OpenLocal(p);
    }
    public void Fund(string id, string provider, decimal credit, decimal gift, decimal? paid, string? unit, string? note = null,long? expected=null) => Write(() =>
    {
        var p = ActiveProvider(provider);
        RequireLocal(provider);
        Require(Name(id) == id && !id.StartsWith("remote:",StringComparison.Ordinal));
        Require(credit >= 0 && gift >= 0 && credit + gift > 0 && paid is not < 0 && (note?.Length ?? 0) <= 256);
        decimal oldCredit=0;
        long stamp=Now,revision=0;
        string day = Day(stamp, Settings.Offset);
        var w = WalletOf(provider);
        if (One("SELECT data FROM movements WHERE id=$0", Name(id)) is string prior)
        {
            var old = Unpack<Movement>(prior);
            Require(CurrentEntry("movement",id,provider) && old.Kind=="入账" && provider==old.Provider && (expected==null || old.Revision==expected),"记录已更新，请重新打开");
            Require(credit+gift==old.Amount || expected!=null && One("SELECT 1 FROM config WHERE k=$0","link:"+id)==null,"已关联的到账不能更改总额");
            oldCredit=old.Credit;
            revision=old.Revision+1;
            day = old.Day; stamp=old.At;
            w = w with { Credit = w.Credit - old.Credit, Gift = w.Gift - old.Amount + old.Credit };
        }
        else Require(expected==null,"原记录已不存在");
        var move = new Movement(id, provider, day, "入账", credit + gift, credit, credit == 0 ? null : paid,
            credit == 0 ? null : paid == null ? p.Currency : Currency(unit ?? p.Currency), note,stamp,Revision:revision);
        TrackFunding(Period(provider).Id,id,stamp,credit,extra:gift);
        RecordDevice(Period(provider).Id,"credit",credit-oldCredit,stamp,"fund");
        Move(move); SaveWallet(provider, w with { Credit = w.Credit + credit, Gift = w.Gift + gift });
    });
    public Movement Correct(string provider,string field,decimal expected,decimal target,bool linked,decimal expectedBalance,bool confirm,string? note)
    {
        Movement? result=null;
        Write(()=>
        {
            ActiveProvider(provider);
            RequireLocal(provider);
            var raw=WalletOf(provider);
            var w=Combined(provider,raw);
            var old=field switch
            {
                "累计消费"=>w.NetSpent,"历史消费"=>w.PastSpent,"消费总额"=>w.TotalSpent,
                "历史充值"=>w.PastCredit, _=>throw new InvalidDataException("请选择需更正的项目")
            };
            Require(old==expected && w.Balance==expectedBalance,"数据已变化，请重新预览");
            Require(target>=0 && target!=old && (note?.Length??0)<=256,"请填写不同的非负金额，备注不超过 256 字");
            decimal delta=target-old;
            decimal impact=linked ? field=="历史充值" ? delta : -delta : 0;
            var revised=field switch
            {
                "历史充值"=>w with { PastCredit=target },
                "历史消费"=>w with { PastSpent=target },
                "消费总额" when target<w.PastSpent=>w with { PastSpent=target,SpendingCorrection=-w.Spent },
                _=>w with { SpendingCorrection=w.SpendingCorrection+delta }
            };
            revised=revised with { Adjust=w.Adjust+impact };
            _=revised.Balance; _=revised.TotalSpent; _=revised.TotalCredit;
            result=new(Id(),provider,Day(Now,Settings.Offset),field+"更正",delta,Note:note,At:Now,Before:old,After:target,BalanceDelta:impact);
            if(confirm)
            {
                Move(result);
                var link=SyncLinks().SingleOrDefault(l=>l.Provider==provider && l.Backup && !l.Modern);
                var history=field=="历史充值"?"pastCredit":revised.PastSpent!=w.PastSpent?"pastSpent":null;
                var saved=raw with {Adjust=raw.Adjust+impact,SpendingCorrection=raw.SpendingCorrection+(revised.SpendingCorrection-w.SpendingCorrection),
                    PastCredit=history=="pastCredit"?revised.PastCredit:raw.PastCredit,
                    PastSpent=history=="pastSpent"?revised.PastSpent:raw.PastSpent};
                SaveWallet(provider,saved);
                if(link!=null)
                {
                    CaptureFields(link,history);
                    RefreshWalletCopy(link,false);
                }
                else if(Imported(provider) is {} copy)
                {
                    var d=copy.Delta;
                    Put("wallet:import:"+provider,copy with {Delta=d with {
                        PastCredit=revised.PastCredit-saved.PastCredit,PastSpent=revised.PastSpent-saved.PastSpent}});
                }
            }
        });
        return result!;
    }
    void Move(Movement m)
    {
        m=m with {Period=m.Period??Period(m.Provider).Id};
        if(m.Kind=="入账" && One("SELECT data FROM movements WHERE id=$0",m.Id) is string old)
            ChangeMovement(Unpack<Movement>(old),-1);
        var data=Pack(m);
        if(Run("UPDATE movements SET data=$0 WHERE id=$1 AND provider=$2 AND day=$3",data,m.Id,m.Provider,m.Day)==0)
            Run("INSERT INTO movements VALUES($0,$1,$2,$3)",m.Id,m.Provider,m.Day,data);
        TagEntry("movement",m.Id,m.Provider,m.Day,m.At,m.Period);
        ChangeMovement(m,1);
        SyncDayChanged(m.Period,m.Day);
    }
    public void Adjust(string provider, decimal expected, decimal balance) => Write(() =>
    {
        ActiveProvider(provider);
        RequireLocal(provider);
        var w = WalletOf(provider); Require(Combined(provider,w).Balance == expected, "余额变化，请重新确认");
        Move(new(Id(), provider, Day(Now, Settings.Offset), "校准", balance - expected));
        SaveWallet(provider, w with { Adjust = w.Adjust + balance - expected,DeviceAdjustment=w.DeviceAdjustment+balance-expected });
    });
}
