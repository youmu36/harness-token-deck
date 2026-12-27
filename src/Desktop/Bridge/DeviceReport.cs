using System.Globalization;

namespace Deck;

internal partial class Shell
{
    object DeviceReport(QueryArgs a,CancellationToken cancel)
    {
        string Count(long value)=>value.ToString(CultureInfo.InvariantCulture);
        var view=ledger.DeviceView(a.Str("provider"),a.Opt("device"),a.Opt("first"),a.Opt("last"),cancel);
        return new
        {
            tokens=Count(view.Tokens),requests=Count(view.Requests),unknown=Count(view.Unknown),
            view.HitPercent,view.Tps,view.EstimatedSpeed,view.Cost,view.Paid,
            view.Balance,view.ObservedAt,view.TotalCredit,view.TotalSpent,view.Actual,view.Estimate,
            view.Difference,view.Pending,view.PostedSpend,view.Credit,view.Gift,view.PartialDays,view.Conflicts,view.Refund,view.CreditConflict,
            view.SpendConflict,view.BalanceConflict,view.EstimatedCharge,view.Recalculated,view.CalibrationDay,view.CreditPending,view.SpendPending
        };
    }
}
