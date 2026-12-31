using static Deck.Rules;

namespace Deck;

public sealed record SyncPlan(string Id,string Scope,long Expires,string[] Wallets,string[] Months,
    bool Pricing,bool Daily,bool Unassigned,int Pending,bool Frozen);
public sealed partial class Ledger
{
    readonly Dictionary<string,(SyncPlan Plan,string Stamp)> plans=[];
    string PlanStamp(string scope)
    {
        var owner=SyncOwner();
        return Pack(new {Heads=scope is "all" or "reports"?Rows("SELECT device,lineage,commitId FROM sync_heads WHERE space=$0 ORDER BY device,lineage",owner.Space):[],
            owner.Space,owner.Device,owner.Lineage,owner.Scope,owner.Sequence,owner.Settings,
            Rows=scope is "all" or "reports"?PendingSync():[],
            Wallets=SyncLinks().Where(l=>scope=="all" || scope=="reports" && !l.Modern ||
                l.Modern && (scope=="wallets" || scope==l.WalletId))
                .Select(l=>new {l.WalletId,l.LocalPeriod,Local=DeviceAmounts(l.LocalPeriod).Revision,
                    Credit=l.Split?RowHead(l.LocalPeriod,"credit"):0,Spend=l.Split?RowHead(l.LocalPeriod,"spend"):0,
                    Versions=Packets(l.WalletId).Select(p=>p.Id)}).ToArray()});
    }
    public SyncPlan PlanMerge(string scope)
    {
        if(scope is "all" or "reports")Summarize(default);
        lock(gate)
        {
            var owner=SyncOwner();
            Require(scope is "all" or "wallets" or "reports" || SyncLinks().Any(l=>l.Modern && l.WalletId==scope));
            var reports=scope is "reports" or "all";
            var dirty=reports?PendingSync():[];
            var links=SyncLinks().Where(l=>l.Modern?scope!="reports" && (scope is "all" or "wallets" || scope==l.WalletId) &&
                PendingBook(l):reports && dirty.Length>0).ToArray();
            var plan=new SyncPlan(Id(),scope,Now+300000,links.Select(l=>l.Alias).ToArray(),
                dirty.Where(d=>d.Month!="state").Select(d=>d.Month).Distinct().Order().ToArray(),
                reports && owner.Settings.Pricing,reports && owner.Settings.DailyUsage,reports && owner.Settings.Unassigned,
                dirty.Length+links.Count(l=>l.Modern),reports && Outbox(owner)!=null);
            plans.Clear();
            plans[plan.Id]=(plan,PlanStamp(scope));
            return plan;
        }
    }
    internal void CheckPlan(string id,string? scope)
    {
        lock(gate)
            Require(plans.TryGetValue(id,out var draft) && draft.Plan.Expires>Now && draft.Plan.Scope==(scope??"all") &&
                draft.Stamp==PlanStamp(draft.Plan.Scope),"范围、账目或云端版本已变化，请重新预览");
    }
}
