using static Deck.Rules;

namespace Deck;

public sealed record ReceiptContext(string Provider,string? CandidateId,Binding Binding,string PeriodId,long Revision,
    long Cutoff,long Through,string Owner,bool History,int Offset,string? PaidUnit,string? SharedPeriod=null);
public sealed record ReviewItem(int Index,long At,decimal? Amount,decimal? Paid,string? Unit,string Kind,
    bool Review,decimal Gift,string? Issue,bool Blocked);
public sealed record ReceiptReview(string Id,long Revision,bool Complete,bool History,string? Issue,int Count,int Pending,
    int Excluded,decimal Credit,decimal Gift,Dictionary<string,decimal> Paid,int Page,ReviewItem[] Rows,long? First,long? Last,
    int Pages,long? From,long? Through,string? PaidUnit);
public sealed record ReceiptDecision(int Index,string Kind,decimal Gift=0,string? Unit=null);

internal sealed class ReceiptDraft(ReceiptContext scope,ReceiptRow[] rows,ReceiptRange range,long expires)
{
    internal readonly ReceiptContext Scope=scope;
    internal string? PaidUnit=scope.PaidUnit;
    internal readonly HashSet<int> Reviewed=[];
    internal readonly ReceiptRow[] Rows=rows;
    internal readonly HashSet<int> Blocked=rows.Select((r,i)=>(r,i))
        .Where(x=>x.r.Kind is "refund" or "unknown" or "boundary").Select(x=>x.i).ToHashSet();
    internal readonly bool Complete=range.Complete;
    internal readonly string? Issue=range.Issue;
    internal readonly int Pages=range.Pages;
    internal readonly long? From=range.From;
    internal readonly long? Through=range.Through;
    internal readonly long Expires=expires;
    internal long Revision=1;
    internal bool Sealed;
    internal decimal Credit=>Rows.Where(r=>!r.Review && r.Kind is "credit" or "mixed").Sum(r=>r.Amount!.Value-r.Gift);
    internal ReceiptReview Page(string id,int page)
    {
        Require(page is >=0 and <500);
        var paid=new Dictionary<string,decimal>();
        foreach(var row in Rows)
            if(row is {Review:false,Kind:"credit" or "mixed",Unit:string unit,Paid:decimal value})
                paid[unit]=paid.GetValueOrDefault(unit)+value;
        int skip=page*25;
        var items=Rows.Skip(skip).Take(25).Select((r,i)=>new ReviewItem(skip+i,r.At,r.Amount,r.Paid,r.Unit,r.Kind,
            r.Review,r.Gift,r.Issue,Blocked.Contains(skip+i))).ToArray();
        return new(id,Revision,Complete,Scope.History,Issue,Rows.Length,Rows.Count(r=>r.Review),
            Rows.Count(r=>r.Kind=="excluded"),Credit,Rows.Where(r=>!r.Review).Sum(r=>r.Gift),paid,page,items,
            Rows.FirstOrDefault()?.At,Rows.LastOrDefault()?.At,Pages,From,Through,PaidUnit);
    }
}

public sealed partial class Ledger
{
    readonly Dictionary<string,ReceiptDraft> receiptDrafts=[];
    public ReceiptContext ReceiptScope(string provider,string? candidateId,bool history,string? unit)
    {
        lock(gate)
        {
            ActiveProvider(provider);
            var state=Period(provider);
            var candidate=candidateId==null?null:CandidateFor(candidateId,provider);
            var binding=candidate?.Proposal.Binding??Remote(provider)??throw new InvalidDataException("需要本机站点授权");
            var reading=candidate?.Reading??state.Data.Last;
            Require(reading!=null && (candidate!=null?history:state.Remote),"请先核对远程余额");
            var owner=binding.Kind=="New API"?binding.User:binding.Kind=="sub2api 账户"?
                reading!.AccountId?.ToString(System.Globalization.CultureInfo.InvariantCulture):null;
            Require(owner!=null,"此授权无法核对账户身份，请使用账户登录或手动填写");
            var site=new Uri(binding.Address).Host;
            unit??=state.PaidUnit??(site is "moyuu.cc" or "long.moyuu.cc" or "sub.vankit.top"?"CNY":null);
            var link=candidate==null && history?ActiveLink(state):null;
            var cutoff=candidate?.Reading.At??link?.Cutoff??state.Start;
            Require(!history || reading!.At>=cutoff,"请先刷新余额，核实共同开账时点之后的账户");
            return new(provider,candidateId,binding,state.Id,state.Revision,cutoff,
                reading!.At,owner!,history,state.Offset,string.IsNullOrEmpty(unit)?null:Currency(unit),link?.PeriodId);
        }
    }

    public ReceiptReview StageReceipts(ReceiptContext scope,string owner,ReceiptRange range)
    {
        Require(scope.Owner==owner && range.Rows.Length<=10000,"无法核对网页账户或数据量过大");
        var list=new List<ReceiptRow>();
        var counts=new Dictionary<string,int>();
        foreach(var item in range.Rows.OrderBy(r=>r.At))
        {
            if(item.At<0 || item.At>scope.Through || item.Kind=="excluded" && item.Amount==null)continue;
            if(item.At/1000==scope.Cutoff/1000)
            {
                list.Add(item with {Kind="boundary",Review=true,Issue="与开账时刻同秒，请人工核对"});continue;
            }
            if((item.At<scope.Cutoff)!=scope.History)continue;
            Require(item.Amount is not <0 && item.Paid is not <0 && item.Unit is null or "USD" or "CNY" &&
                item.Gift>=0 && (item.Amount==null || item.Gift<=item.Amount) &&
                (item.Review || item.Kind=="excluded" || item.Amount>0 && item.Kind is "credit" or "mixed" or "gift"),
                "请核对到账金额、赠送与实付币种");
            var reference=RemoteClient.ReceiptKey(item,counts);
            list.Add(item with {Reference=reference});
        }
        lock(gate)
        {
            CheckReceiptOwner(scope);
            foreach(var old in receiptDrafts.Where(x=>x.Value.Expires<=Now).ToArray())receiptDrafts.Remove(old.Key);
            Require(receiptDrafts.Count<4,"请关闭其他充值预览后再试");
            var id=Id();
            var draft=new ReceiptDraft(scope,list.ToArray(),range,Now+900000);
            receiptDrafts.Add(id,draft);
            return draft.Page(id,0);
        }
    }
    void CheckReceiptOwner(ReceiptContext scope)
    {
        var state=Period(scope.Provider);
        Require(state.Id==scope.PeriodId && state.Revision==scope.Revision,StaleWallet);
        if(scope.History && scope.CandidateId==null)Require(ActiveLink(state)?.PeriodId==scope.SharedPeriod,StaleWallet);
        var current=scope.CandidateId==null?Remote(scope.Provider):CandidateFor(scope.CandidateId,scope.Provider).Proposal.Binding;
        Require(current?.Id==scope.Binding.Id,"核对账户已改变，请重新读取");
    }
    ReceiptDraft ReviewFor(string id)
    {
        if(!receiptDrafts.TryGetValue(id,out var draft) || draft.Expires<=Now)throw new InvalidDataException(StaleWallet);
        CheckReceiptOwner(draft.Scope);
        return draft;
    }
    public void DiscardReceipts(string id){lock(gate)receiptDrafts.Remove(id);}
    public ReceiptReview ReceiptRows(string id,int page){lock(gate)return ReviewFor(id).Page(id,page);}

    // Only unmarked payments use this default. Keep printed units and explicit decisions for mixed currency lists.
    public ReceiptReview ReviewCurrency(string id,long revision,string unit,int page)
    {
        lock(gate)
        {
            var draft=ReviewFor(id);
            Require(!draft.Sealed && revision==draft.Revision && page is >=0 and <500,StaleWallet);
            draft.PaidUnit=Currency(unit);
            for(int i=0;i<draft.Rows.Length;i++)
            {
                var row=draft.Rows[i];
                if(row.Paid==null || row.CurrencyShown || draft.Reviewed.Contains(i) ||
                    row.Kind is not ("credit" or "mixed" or "suggestion"))continue;
                var resolved=row.NeedsCurrency && row.Source=="log" && row.Amount>0;
                draft.Rows[i]=row with {Unit=unit,NeedsCurrency=false,Review=!resolved && row.Review,Issue=resolved?null:row.Issue};
            }
            draft.Revision++;
            return draft.Page(id,page);
        }
    }

    public ReceiptReview ReviewReceipts(string id,long revision,ReceiptDecision[] decisions,int page)
    {
        lock(gate)
        {
            var draft=ReviewFor(id);
            Require(!draft.Sealed && revision==draft.Revision && page is >=0 and <500 && decisions.Length is >0 and <=25 &&
                decisions.Select(x=>x.Index).Distinct().Count()==decisions.Length,StaleWallet);
            var updates=decisions.Select(edit=>
            {
                Require(edit.Index>=0 && edit.Index<draft.Rows.Length);
                var item=draft.Rows[edit.Index];
                if(edit.Kind=="excluded")return (edit.Index,Row:item with {Kind="excluded",Review=false,Gift=0});
                Require(item.Amount>0 && !draft.Blocked.Contains(edit.Index) &&
                    edit.Kind is "gift" or "credit" or "mixed","请单独核对退款、未知格式或开账边界");
                var gift=edit.Kind=="gift"?item.Amount!.Value:edit.Kind=="credit"?0:edit.Gift;
                Require(edit.Kind!="mixed" || gift>0 && gift<item.Amount,"请检查赠送部分");
                var unit=edit.Unit??item.Unit;
                if(item.Paid!=null && edit.Kind!="gift")Require(unit is "CNY" or "USD","请选择实付币种");
                return (edit.Index,Row:item with {Kind=edit.Kind,Review=false,Gift=gift,
                    Unit=edit.Kind=="gift"?null:unit,Issue=null});
            }).ToArray();
            foreach(var (index,row) in updates){draft.Rows[index]=row;draft.Reviewed.Add(index);}
            draft.Revision++;
            return draft.Page(id,page);
        }
    }
}
