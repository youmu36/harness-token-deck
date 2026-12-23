using static Deck.Rules;
using System.Globalization;
using System.Text.Json;

namespace Deck;

public record Binding(string Id,string Provider,string Kind,string Address,string? User,string Currency,
    Reading? Last=null,string State="待查询",bool Stale=false,RemotePeriod? Period=null,string? KeyGroup=null,
    long? DetailSince=null,string? DetailState=null);
public record RemotePeriod(long From,decimal Opening,decimal? Debit,decimal Receipts=0,decimal Rounding=0);
public record Reading(long At,decimal Balance,decimal? Used=null,decimal? Scale=null,long? AccountId=null,decimal? Recharged=null);
public record Evidence(string Id,string Provider,string Binding,long From,long At,string Day,decimal Balance,decimal? Debit,decimal? Net,string? Kind=null,
    decimal? BalanceDelta=null,decimal? LocalEstimate=null,decimal? Candidate=null,string? Proof=null,decimal? Original=null,long Revision=0,
    long? ObservedAt=null,decimal? VerifiedAmount=null,bool PaymentUnknown=false);
public record Marker(string Kind, decimal Credit=0,decimal? Paid=null,string? Unit=null,string? Link=null,string? Note=null);
public record Funds(Evidence Observation, Marker? Mark);
public record BalanceInfo(decimal Amount,string Source,Binding? Remote,int Pending,int SmallCount=0,decimal SmallTotal=0,string? WebSite=null);
public record Reconciliation(string Id,string Provider,long From,long Until,decimal Actual,decimal? Estimate,long Missing,string Day,decimal Refund=0);

public sealed partial class Ledger
{
    public Binding? Remote(string provider)
    {
        lock(gate) return One("SELECT v FROM config WHERE k=$0","binding:"+provider) is string json?Unpack<Binding>(json):null;
    }
    public Binding[] Bindings()
    {
        lock(gate) return Rows("SELECT v FROM config WHERE k LIKE 'binding:%'").Select(r=>Unpack<Binding>(r[0])).ToArray();
    }
    public static string Site(string kind,string address)
    {
        if(kind=="DeepSeek") return "https://api.deepseek.com";
        Require(Uri.TryCreate(address,UriKind.Absolute,out var uri) && uri.Scheme=="https" && uri.UserInfo=="" &&
            uri.Query=="" && uri.Fragment=="" && (uri.AbsolutePath is "/" or "/v1" or "/v1/" ||
                kind is "sub2api" or "sub2api 账户" && uri.AbsolutePath is "/keys" or "/keys/"), "请填写 HTTPS 站点根地址，sub2api 也可填写 /keys 地址");
        return uri!.GetLeftPart(UriPartial.Authority);
    }
    public Binding Bind(string provider,string kind,string address,string? user,string? identity=null,string? keyGroup=null,string? expectedFile=null,string? confirmedSite=null,string? expectedBinding=null)
    {
        Binding? result=null;
        Write(()=>
        {
            var p=ActiveProvider(provider);
            Require(expectedBinding==null || (Remote(provider)?.Id??"")==expectedBinding,"绑定已改变，请重新登录");
            Require(kind is "New API" or "sub2api" or "sub2api 账户" or "DeepSeek");
            address=Site(kind,address);
            if(WebAccount(provider) is {} web)
                Require(kind=="sub2api" && web.Address==address,"更换站点或账户类型前，请先解除网页倍率授权");
            if(kind=="New API") Require(user is {Length:>0 and <=20} && user.All(char.IsAsciiDigit) && user.Any(c=>c!='0'),"请填写有效的用户 ID");
            Require(kind=="DeepSeek" || p.Currency=="USD","账户币种须为 USD");
            Require(identity==null || Guid.TryParseExact(identity,"N",out _));
            if(keyGroup!=null)
            {
                Require(kind is "sub2api" or "DeepSeek" && identity==null,"此接口需要独立账户授权");
                Require(confirmedSite==address,"请在授权窗口核对余额查询站点");
                ValidateReuse(p,keyGroup,expectedFile);
                var key=SecretRef(keyGroup)!;
                var pinned=key.Site??(Remote(provider) is {KeyGroup:{} prior,Address:var origin} && prior==keyGroup?origin:null);
                Require(pinned==null || pinned==address,"此密钥已授权给其他站点，请先重新绑定分组密钥");
                Put("group-key:"+keyGroup,key with {Site=address});
            }
            if(Remote(provider)!=null)RevokeBinding(provider);
            result=new(identity??Id(),provider,kind,address,kind=="New API"?user:null,p.Currency,KeyGroup:keyGroup);
            ForgetTraySlot(provider);
            Put("binding:"+provider,result);
            RememberTrayActivity([(provider,LatestUse(provider))]);
        });
        ScheduleChanged?.Invoke();
        return result!;
    }
    string ValidateReuse(Provider p,string group,string? expectedFile)
    {
        var g=Find<PriceGroup>("price_groups",group);
        Require(g.Provider==p.Id && g.State=="active" && p.State=="active","请选择本供应商的有效价格组");
        var key=SecretRef(group)??throw new InvalidDataException("请先为此价格组绑定密钥");
        Require(key.File==expectedFile,"分组密钥已变化，请重新确认");
        return key.File;
    }
    // Binding identity is independent from the protected file, including after reauthorisation.
    public string CredentialFile(Binding binding)
    {
        lock(gate)
        {
            var current=Remote(binding.Provider);
            Require(current!=null && current.Id==binding.Id && current.Kind==binding.Kind && current.Address==binding.Address &&
                current.KeyGroup==binding.KeyGroup,"此远程授权已失效");
            if(binding.KeyGroup==null)return binding.Id;
            Require(binding.Kind is "DeepSeek" or "sub2api");
            var p=ActiveProvider(binding.Provider);
            var key=SecretRef(binding.KeyGroup);
            Require(key?.Site!=null ? key.Site==binding.Address : p.Api!=null && SameApi(p.Api,binding.Address),
                "余额站点已变化，请重新授权");
            return ValidateReuse(p,binding.KeyGroup,key?.File);
        }
    }
    void RevokeBinding(string provider)
    {
        if(Remote(provider) is {} old)RemoveFactorLinks(old);
        Run("DELETE FROM config WHERE k=$0","binding:"+provider);
        InvalidateMatches();
        ForgetTraySlot(provider);
    }
    public event Action? AuthorizationExpired;
    public void RevokeIfCurrent(Binding account)
    {
        bool removed=false;
        Write(()=>{if(Remote(account.Provider)?.Id==account.Id){RevokeBinding(account.Provider);removed=true;}},schedule:true);
        if(removed)AuthorizationExpired?.Invoke();
    }
    public void Unbind(string provider)
    {
        Write(()=>RevokeBinding(provider));
        ScheduleChanged?.Invoke();
    }
    public bool Active(string id)=>ActiveUntil(id)!=null;
    internal long? ActiveUntil(string id)
    {
        lock(gate) return (long?)One("""
            SELECT b.last+480000 FROM branches b WHERE b.last>$1
            AND EXISTS(SELECT 1 FROM facts INDEXED BY sessions WHERE branch=b.id AND provider=$0)
            ORDER BY b.last DESC LIMIT 1
            """,id,Now-480000);
    }
    public bool CaughtUp(string id)
    {
        lock(gate) return All.Where(s=>s.Root!="" && (!s.Reviewed||s.Paused||s.Behind)).All(s=>
            (s.Version==null || Find<Edition>("versions",s.Version).Provider!=id) &&
            (s.AutoGroup || !Assigned(s.Name).Any(a=>One("SELECT 1 FROM price_groups WHERE id=$0 AND provider=$1",a.Group,id)!=null)) &&
            (!s.AutoGroup || !Routes(s.Name).Any(r=>(r.GroupId??r.Matched) is string group &&
                One("SELECT 1 FROM price_groups WHERE id=$0 AND provider=$1",group,id)!=null)) &&
            One("SELECT 1 FROM facts WHERE provider=$0 AND source=$1 AND branch IS NOT NULL AND settled=0 LIMIT 1",id,s.Name)==null);
    }
    public void RemoteState(Binding binding,string state,bool failed=false)=>Write(()=>
    {
        if(Remote(binding.Provider) is Binding current && current.Id==binding.Id)
            Put("binding:"+binding.Provider,current with { State=state,Stale=failed||current.Stale });
    });
    public void Observe(Binding binding,Reading next,ReceiptBatch? details=null,string? detailFailure=null)=>Write(()=>
    {
        if(Remote(binding.Provider) is not Binding current || current.Id!=binding.Id) return;
        var old=current.Last;
        if(old!=null && next.At<=old.At) return;
        Require(next.Used is not <0);
        Require(old?.AccountId==null || next.AccountId==old.AccountId,"账户身份已改变，请重新绑定");
        bool comparable=old!=null && old.Scale==next.Scale && !(next.Used<old.Used) && !(next.Recharged<old.Recharged);
        decimal? debit=comparable ? next.Used-old!.Used : null;
        decimal? net=comparable ? next.Balance-old!.Balance+(debit??0) : null;
        var day=Day(next.At,Settings.Offset);
        var e=new Evidence(Id(),current.Provider,current.Id,old?.At??next.At,next.At,day,next.Balance,debit,net);
        // Keep one continuous cumulative-debit interval per account and day, without balance jitter.
        if(debit!=null)
        {
            var prior=One("SELECT data FROM evidence WHERE provider=$0 AND binding=$1 AND day=$2 ORDER BY rowid DESC LIMIT 1",e.Provider,e.Binding,day);
            var previous=prior==null?null:Unpack<Evidence>(prior);
            var edge=e with {Net=null};
            if(previous?.At==e.From && previous.Debit!=null && Day(e.From,Settings.Offset)==day &&
                Day(previous.From,Settings.Offset)==day)
            {
                edge=edge with {From=previous.From,Id=previous.Id,Debit=previous.Debit+debit};
                Run("UPDATE evidence SET data=$0 WHERE id=$1",Pack(edge),edge.Id);
            }
            else Run("INSERT INTO evidence VALUES($0,$1,$2,$3,$4)",edge.Id,edge.Provider,edge.Binding,day,Pack(edge));
        }
        RemotePeriod? period=current.Period;
        if(!comparable)
        {
            ReportObservation(e,old==null?"初始基线":"计量口径变化，重新建立基线");
            period=null;
        }
        else
        {
            var changed=next.Balance!=old!.Balance || debit>0;
            var estimate=debit==null?IntervalSpend(e.Provider,old.At,next.At):null;
            var increase=old.AccountId!=null?next.Recharged-old.Recharged:null;
            if(changed || period!=null || estimate>0 || increase>0 || details?.Items.Length>0)
            {
                period??=new(old.At,old.Balance,0);
                period=period with { Debit=period.Debit+debit };
                // A released hold can offset earlier negative residuals. Do not count it as new money.
                var residual=next.Balance-period.Opening+(period.Debit??0)-period.Receipts+period.Rounding;
                var candidate=net!.Value+(estimate??0);
                if(period.Debit!=null)candidate=Math.Min(candidate,residual);
                var verified=details!=null && MergeDeposits(current,next,details,e,ref period);
                // The upstream counter covers all positive credits. Treat it as an interval total,
                // never a payment receipt or proof of the number of orders.
                if(!verified && (increase>0 || candidate>=1m))
                {
                    var incoming=increase>0?increase.Value:decimal.Ceiling(candidate);
                    var receipt=e with {Id=Id(),Net=incoming,BalanceDelta=next.Balance-old.Balance,
                        LocalEstimate=estimate,Candidate=increase>0?null:candidate,Proof=increase>0?"账户累计增加 · 区间合计":null};
                    if(Candidates(receipt).Length>0 || increase>0 && Math.Abs(candidate-incoming)>.000001m) Put("pending:"+receipt.Id,e.Provider);
                    else Classify(receipt,new("充值"));
                    ReportObservation(receipt,"远程到账");
                    period=period with { Receipts=period.Receipts+incoming,Rounding=period.Rounding+(increase>0?0:incoming-candidate) };
                }
                // No posting on every poll. Close once after the last branch and a stable reading.
                if(!changed && !verified && !(increase>0) && !Active(e.Provider) && CaughtUp(e.Provider))
                {
                    var balanceChange=next.Balance-period.Opening-period.Receipts;
                    if(period.Debit>0 || period.Debit==null && balanceChange<0)
                        ReportObservation(e with {From=period.From,Debit=period.Debit,Net=period.Debit==null?balanceChange:null},"静默汇总");
                    period=null;
                }
            }
        }
        Put("binding:"+current.Provider,current with {Last=next,State="已同步",Stale=false,Period=period,
            DetailSince=!comparable?next.At:current.DetailSince??old!.At,
            DetailState=detailFailure??(details==null?current.DetailState:details.State+" · "+details.Items.Length+" 条候选")});
    });
    // Same boundaries as calibration. Only priced live facts from this provider are evidence.
    decimal? IntervalSpend(string provider,long from,long until)
    {
        decimal? total=null;
        foreach(var row in StreamRows("""
            SELECT amount FROM facts WHERE provider=$0 AND branch IS NOT NULL AND at>$1 AND at<=$2
            """,default,provider,from,until))
        {
            if(row[0] is not string amount)return null;
            total=(total??0)+decimal.Parse(amount,CultureInfo.InvariantCulture);
        }
        return total;
    }
    void IndexReport(Evidence e)=>Run("INSERT INTO remote_days VALUES($0,$1,$2)",e.Id,e.Provider,e.Day);

    void ReportObservation(Evidence e,string kind)
    {
        Run("INSERT INTO remote_reports VALUES($0,$1,$2)",e.Id,e.Provider,Pack(e with {Kind=kind}));
        if((long)One("PRAGMA user_version")!>=108)IndexReport(e);
    }
    Evidence Receipt(string id)
    {
        var e=Find<Evidence>("remote_reports",id);
        Require(e.Kind is "远程到账" or "历史净增加","只有到账记录可以分类");
        return e;
    }

    Marker? MarkOf(string id) => One("SELECT v FROM config WHERE k=$0","mark:"+id) is string data?Unpack<Marker>(data):null;
    public Funds[] Observations(string provider,int page=0,CancellationToken cancel=default)
    {
        lock(gate) return StreamRows("SELECT data FROM remote_reports WHERE provider=$0 ORDER BY rowid DESC LIMIT 100 OFFSET $1",cancel,provider,Math.Max(page,0)*100L).ToArray()
            .Select(r=>Unpack<Evidence>(r[0])).Select(e=>new Funds(e,MarkOf(e.Id))).ToArray();
    }
    Movement[] Candidates(Evidence e) => Rows("SELECT data FROM movements WHERE provider=$0 AND day BETWEEN $1 AND $2 ORDER BY rowid DESC",
        e.Provider,Day(e.From,Settings.Offset),Day(e.ObservedAt??e.At,Settings.Offset)).Select(row=>Unpack<Movement>(row[0]))
        .Where(m=>m.Kind=="入账" && m.Amount==e.Net && (m.At==0 || m.At>=e.From && m.At<=(e.ObservedAt??e.At)) &&
            One("SELECT 1 FROM config WHERE k=$0","link:"+m.Id)==null).ToArray();
    public object MarkDetail(string id)
    {
        lock(gate)
        {
            var observation=Receipt(id);
            var mark=MarkOf(id);
            var candidates=Candidates(observation);
            if(mark?.Link is string linked)candidates=[Find<Movement>("movements",linked),..candidates];
            return new { observation,mark,candidates };
        }
    }
    public Funds[] PendingFunds(string provider,int page,CancellationToken cancel=default)
    {
        lock(gate) return StreamRows("SELECT k FROM config WHERE k LIKE 'pending:%' AND v=$0 ORDER BY rowid DESC LIMIT 100 OFFSET $1",cancel,Pack(provider),Math.Max(page,0)*100L).ToArray()
            .Select(r=>new Funds(Receipt(((string)r[0]!)[8..]),null)).ToArray();
    }
    public void Annotate(string id, Marker mark,decimal? total=null,long? expected=null)=>Write(()=>
    {
        var receipt=Receipt(id);
        Require(expected==null || receipt.Revision==expected,"到账记录已更新，请重新打开");
        var amount=total??receipt.Net;
        Require(amount>0 && (total==null || expected!=null),"请输入有效到账金额并重新核对");
        var prior=MarkOf(id);
        if(amount!=receipt.Net)
        {
            Require(prior?.Kind!="关联","请先解除关联，再更正到账金额");
            var delta=amount!.Value-receipt.Net!.Value;
            AdjustOpenReceipt(receipt,delta);
            receipt=receipt with {Original=receipt.Original??receipt.Net,Net=amount};
        }
        receipt=receipt with {Revision=receipt.Revision+1};
        Run("UPDATE remote_reports SET data=$0 WHERE id=$1",Pack(receipt),id);
        Classify(receipt,mark);
        Run("DELETE FROM config WHERE k=$0","small:"+id);
    });
    public Movement[] SmallReceipts(string provider)
    {
        lock(gate) return Rows("""
            SELECT m.data FROM config c JOIN movements m ON m.id='remote:'||substr(c.k,7)
            WHERE c.k LIKE 'small:%' AND c.v=$0 AND m.provider=$1 ORDER BY c.rowid DESC
            """,Pack(provider),provider).Select(r=>Unpack<Movement>(r[0])).ToArray();
    }
    public void DismissSmall(string provider,string[] ids)=>Write(()=>
    {
        ActiveProvider(provider);
        var candidates=SmallReceipts(provider).ToDictionary(m=>m.Id);
        Require(ids.Length>0 && ids.Distinct().Count()==ids.Length);
        foreach(var key in ids)
        {
            Require(candidates.ContainsKey(key),"记录已更改，请重新核对");
            var id=key[7..];
            var e=Receipt(id);
            Require(e.Provider==provider && e.Net is >0 and <1 && MarkOf(id) is { Kind:"充值",Paid:null,Note:null,Link:null });
            RemoveReceipt(candidates[key]);
            Run("DELETE FROM config WHERE k=$0","mark:"+id);
            Run("DELETE FROM remote_reports WHERE id=$0",id);
            Run("DELETE FROM movements WHERE id=$0",key);
            Run("DELETE FROM config WHERE k=$0","small:"+id);
        }
    });
    void AdjustOpenReceipt(Evidence receipt,decimal delta)
    {
        if(Remote(receipt.Provider) is {Period:{} period} b && b.Id==receipt.Binding && (receipt.ObservedAt??receipt.At)>period.From)
            Put("binding:"+b.Provider,b with {Period=period with {Receipts=period.Receipts+delta,Rounding=period.Rounding+delta}});
    }
    void RemoveReceipt(Movement old)
    {
        var w=WalletOf(old.Provider);
        SaveWallet(old.Provider,w with {Credit=w.Credit-old.Credit,Gift=w.Gift-old.Gift,
            Adjust=w.Adjust+(old.Synced?0:old.Credit+old.Gift)});
    }
    void Classify(Evidence e,Marker mark)
    {
        var id=e.Id;
        var p=ActiveProvider(e.Provider);
        Require(e.Net>0 && mark.Kind is "充值" or "赠送" or "混合" or "退款" or "其他" or "关联" && (mark.Note?.Length??0)<=256);
        var amount=e.Net!.Value;
        decimal credit=mark.Kind switch { "充值"=>amount, "混合"=>mark.Credit, _=>0 };
        Require(credit>=0 && credit<=amount && mark.Paid is not <0);
        Require(mark.Kind!="混合" || credit>0 && credit<amount,"混合标注需同时包含充值与赠送");
        var key="remote:"+id;
        var prior=One("SELECT data FROM movements WHERE id=$0",key) is string json?Unpack<Movement>(json):null;
        if(prior!=null)RemoveReceipt(prior);
        if(mark.Kind is "关联" or "退款" or "其他") Run("DELETE FROM movements WHERE id=$0",key);
        Run("DELETE FROM config WHERE k=$0 OR v=$1 AND k LIKE 'link:%'","pending:"+id,Pack(id));
        if(mark.Kind=="关联")
        {
            var linked=Find<Movement>("movements",Name(mark.Link));
            Require(linked.Kind=="入账" && linked.Provider==p.Id && linked.Amount==amount &&
                One("SELECT 1 FROM config WHERE k=$0","link:"+linked.Id)==null,"请选择同一钱包中金额相符且尚未关联的到账记录");
            Put("link:"+linked.Id,id);
            mark=mark with {Credit=0,Paid=null,Unit=null};
        }
        else
        {
            // The face value of an order or a redeemed code is not proof of a cash payment.
            var unit=credit==0 || e.PaymentUnknown && mark.Paid==null?null:mark.Paid==null?p.Currency:Currency(mark.Unit??p.Currency);
            mark=mark with {Credit=credit,Paid=credit>0?mark.Paid:null,Unit=unit,Link=null};
            if(mark.Kind is "充值" or "混合" or "赠送")
            {
                var synced=prior?.Synced??true;
                if(prior is {Synced:false} && prior.Amount!=amount)
                {
                    var legacy=WalletOf(p.Id);
                    SaveWallet(p.Id,legacy with {Adjust=legacy.Adjust+amount-prior.Amount});
                }
                var w=WalletOf(p.Id);
                SaveWallet(p.Id,w with {Credit=w.Credit+credit,Gift=w.Gift+amount-credit,Adjust=w.Adjust-(synced?0:amount)});
                Move(new(key,p.Id,e.Day,"远程"+mark.Kind,amount,credit,mark.Paid,mark.Unit,mark.Note,e.At,Synced:synced));
            }
        }
        Put("mark:"+id,mark);
    }
    BalanceInfo Balance(string provider,Wallet wallet,bool includeSmall=true)
    {
        var binding=Remote(provider);
        if(binding?.Last is {} reading)binding=binding with {Last=reading with {AccountId=null}};
        if(binding?.User is string user)
            binding=binding with {User=new string('*',Math.Max(1,user.Length-2))+user[^Math.Min(2,user.Length)..]};
        var n=(int)(long)One("SELECT count(*) FROM config WHERE k LIKE 'pending:%' AND v=$0",Pack(provider))!;
        var small=includeSmall?SmallReceipts(provider):[];
        var total=small.Sum(m=>m.Credit);
        var value=Available(binding,()=>wallet.Balance);
        return new(value.Amount,value.Source,binding,n,small.Length,total,WebAccount(provider)?.Address);
    }
}
