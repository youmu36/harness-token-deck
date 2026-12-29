using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    // Only a verified time filter and complete pagination can establish a closed day's income.
    // An observed balance, a successful request or a partial order list cannot prove coverage.
    void ConfirmIncomeDays(WalletPeriod state,ReceiptDraft draft)
    {
        if(draft.Scope.Binding.Kind!="New API" || draft.From is not long first || draft.Through is not long last ||
            draft.Scope.Offset!=Settings.Offset || first>last || last>draft.Scope.Through)return;
        bool changed=false;
        foreach(var group in draft.Rows.GroupBy(r=>Day(r.At,state.Offset)))
        {
            var start=Midnight(group.Key);
            var end=start+86400000L-1;
            if(first>start || last<end || state.Start>=start || group.Any(r=>r.Kind is not ("credit" or "mixed" or "gift")))continue;
            var day=DayOf(state.Id,group.Key);
            if(day.IncomeComplete || day.Unclassified!=0 || day.DefaultCredit!=0 || group.Sum(r=>r.Gift)!=day.Gift ||
                group.Sum(r=>r.Amount!.Value-r.Gift)!=day.Credit)continue;
            var paid=new Dictionary<string,decimal>();
            foreach(var row in group.Where(r=>r.Kind!="gift"))
                if(row is {Unit:string unit,Paid:decimal value} && value!=0)paid[unit]=paid.GetValueOrDefault(unit)+value;
            if(!paid.OrderBy(p=>p.Key).SequenceEqual((day.Paid??[]).OrderBy(p=>p.Key)))continue;
            if(group.Any(r=>r.Kind!="gift" && (r.Unit==null || r.Paid==null)))continue;
            SaveDay(state.Id,group.Key,day with {Through=Math.Max(day.Through,end),IncomeComplete=true});
            changed=true;
        }
        if(changed)Revise(state.Provider);
    }
}
