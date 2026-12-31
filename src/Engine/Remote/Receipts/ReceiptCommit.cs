using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    public int SaveReceiptEvidence(string id,long revision,bool complete)
    {
        int saved=0;
        Write(()=>
        {
            var draft=ReviewFor(id);
            var scope=draft.Scope;
            Require(scope.CandidateId==null && draft.Revision==revision,StaleWallet);
            if(complete)RequireComplete(draft);
            var prefix="receipt-note:"+scope.PeriodId+":";
            foreach(var row in draft.Rows.Where(r=>!r.Review && r.Reference!=null && r.Kind is "credit" or "gift" or "mixed"))
                saved+=Run("INSERT OR IGNORE INTO config VALUES($0,$1)",prefix+row.Reference,Pack(row));
            if(complete)Put("reviewed:"+scope.PeriodId+":"+scope.History,new {draft.From,draft.Through,draft.Pages});
        });
        return saved;
    }

    static void RequireComplete(ReceiptDraft draft)
    {
        Require(draft.Complete && !draft.Rows.Any(r=>r.Review),"记录范围不完整或有待核对项目，只可参考小计");
    }

    decimal ConfirmedHistory(string candidate,string evidence)
    {
        var draft=ReviewFor(evidence);
        RequireComplete(draft);
        Require(draft.Scope.CandidateId==candidate && draft.Scope.History,"到账证据与候选账户不匹配");
        draft.Sealed=true;
        return draft.Credit;
    }
    public WalletPreview PreviewReceipts(string id,long revision)
    {
        lock(gate)
        {
            var draft=ReviewFor(id);
            RequireComplete(draft);
            var scope=draft.Scope;
            Require(scope.CandidateId==null && draft.Revision==revision,StaleWallet);
            var state=Period(scope.Provider);
            var before=scope.History?SupplementBase(state,"credit",scope.Cutoff,ActiveLink(state)):
                AxisTotal(state,"credit",scope.Through);
            var after=scope.History?draft.Credit:before+ReceiptPlan(state,draft).Delta;
            var outcome=after==before?"aligned":scope.History && after<before?"rejected":"applied";
            var view=new WalletPreview(Id(),scope.Provider,"receipts",Math.Min(Now+300000,draft.Expires),
                scope.History?scope.Cutoff:scope.Through,before,after,0,Axis:"credit",Outcome:outcome);
            draft.Sealed=true;
            return Remember(new(view,state,scope.Binding.Id,ReceiptSet:id,SharedPeriod:scope.SharedPeriod));
        }
    }
    (Deposit[] Fresh,Evidence[] Replaced,decimal Delta) ReceiptPlan(WalletPeriod state,ReceiptDraft draft)
    {
        var deposits=draft.Rows.Where(r=>r.Kind is "credit" or "mixed" or "gift").Select(r=>
            new Deposit(r.Source=="wallet" && !r.Reference!.StartsWith("new:",StringComparison.Ordinal)?
                "new:"+r.Reference:r.Reference!,r.At,r.Amount!.Value,"网页核对",r.Gift,r.Kind=="gift"?null:r.Paid,
                r.Kind=="gift"?null:r.Unit,OrderNumber:r.Order==null?null:"order-no:"+r.Order)).ToArray();
        var fresh=deposits.Where(d=>!ReceiptSeen(state,d)).Take(501).ToArray();
        Require(fresh.Length<=500,"请缩小查询范围，每次确认不超过 500 笔新增到账");
        Require(fresh.SelectMany(i=>i.References()).GroupBy(x=>x).All(g=>g.Count()==1),
            "同一凭据不能重复采用");
        Require(!fresh.Any(d=>OverlappingReceipt(state,d)),"与已确认的其他来源记录可能重叠，请复核原到账");
        var delta=fresh.Sum(x=>x.Amount-x.Bonus);
        var replaced=new List<Evidence>();
        if(fresh.Length>0)
            foreach(var previous in ReplaceableReports(state,fresh.Min(d=>d.At)-1,draft.Scope.Through))
            {
                var matching=fresh.Where(d=>d.At>previous.From && d.At<=previous.At).ToArray();
                if(matching.Length==0)continue;
                Require(matching.Sum(d=>d.Amount)==previous.Net,"与已有到账部分重叠，请先核对原记录");
                delta-=MarkOf(previous.Id)?.Credit??0;
                replaced.Add(previous);
            }
        return (fresh,replaced.ToArray(),delta);
    }
    void ApplyImportedReceipts(WalletPeriod state,WalletDraft confirmation)
    {
        var draft=ReviewFor(confirmation.ReceiptSet!);
        var v=confirmation.View;
        RequireComplete(draft);
        if(draft.Scope.History)
        {
            ApplySupplement(state,confirmation with {Supplement=new(state.Provider,state.Id,state.Revision,"credit",v.Cutoff,v.After)});
        }
        else
        {
            var (fresh,replaced,delta)=ReceiptPlan(state,draft);
            Require(delta==v.Delta,StaleWallet);
            var handled=new HashSet<string>();
            foreach(var previous in replaced)
            {
                var matching=fresh.Where(d=>d.At>previous.From && d.At<=previous.At).ToArray();
                RemoveCandidate(state,previous);
                foreach(var item in matching)
                {
                    Require(handled.Add(item.Reference));
                    PostVerified(state,previous,item);
                }
            }
            foreach(var item in fresh.Where(d=>!handled.Contains(d.Reference)))
            {
                var day=Day(item.At,state.Offset);
                var overlaps=StreamRows("""
                    SELECT r.data FROM remote_reports r JOIN wallet_entry e ON e.id=r.id AND e.kind='report'
                    WHERE e.period=$0 AND e.at>=$1
                    """,default,state.Id,item.At).Select(r=>Unpack<Evidence>(r[0]))
                    .Any(e=>e.Kind=="远程到账" && item.At>e.From && item.At<=e.At && e.VerifiedAmount==null);
                Require(!overlaps,"与已确认到账重叠，请在原记录上复核，不会重复导入");
                var observed=new Evidence(Id(),state.Provider,draft.Scope.Binding.Id,item.At-1,item.At,day,
                    state.Data.Last!.Balance,null,item.Amount);
                PostVerified(state,observed,item);
            }
            ConfirmIncomeDays(state,draft);
        }
        if(state.PaidUnit!=draft.PaidUnit && draft.PaidUnit!=null)
        {
            SavePaidUnit(state.Provider,draft.PaidUnit);
            Revise(state.Provider);
        }
    }
    void SavePaidUnit(string provider,string? unit)
    {
        if(unit!=null)Run("UPDATE wallet_state SET paidUnit=$0 WHERE provider=$1",Currency(unit),provider);
    }
}
