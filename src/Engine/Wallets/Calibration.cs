using static Deck.Rules;
using System.Globalization;
namespace Deck;

public record Allocation(string Revision,Dictionary<string,decimal> Days);
public record Calibration(string Id,long From,long Until,decimal Remote,bool Exact,decimal Estimate,decimal Effective,
    decimal Difference,decimal Balance,long Count,long Missing,string? Revision,bool Expired,bool Unsettled);

public sealed partial class Ledger
{
    public Calibration[] Comparisons(string provider,int page,CancellationToken cancel=default)
    {
        lock(gate)
        {
            var first=Midnight(DayAgo(6));
            return StreamRows("""
                SELECT r.data FROM remote_days d JOIN remote_reports r USING(id)
                JOIN wallet_entry e ON e.id=r.id AND e.kind='report'
                JOIN wallet_state s ON s.activePeriod=e.period AND s.provider=d.provider
                WHERE d.provider=$0 AND d.day BETWEEN $1 AND $2 ORDER BY d.day DESC,d.rowid DESC
                """,cancel,provider,DayAgo(6),DayAgo(0))
                .Select(r=>Unpack<Evidence>(r[0])).Where(e=>e.Kind=="静默汇总" && e.From>=first && e.At<=Now)
                .Skip(25*Math.Max(0,page)).Take(25).Select(e=>ComparisonFor(e,out _,cancel)).ToArray();
        }
    }

    Calibration ComparisonFor(Evidence e,out Dictionary<string,decimal> days,CancellationToken cancel)
    {
        Require(e.Kind=="静默汇总" && (e.Debit>0 || e.Debit==null && e.Net<0),"请选择已结算的远程消费");
        var expired=e.From<Midnight(DayAgo(6)) || e.At>Now;
        days=[];
        long count=0,missing=0;
        bool unsettled=false;
        if(!expired)
            foreach(var r in IntervalCharges(e.Provider,e.From,e.At,cancel))
            {
                count++;
                if(r.Amount is not decimal amount){missing++;continue;}
                var day=r.Day;
                if(string.CompareOrdinal(day,DayAgo(6))<0)expired=true;
                days[day]=days.GetValueOrDefault(day)+amount;
                unsettled|=!r.Settled;
            }
        var old=One("SELECT data FROM calibrations WHERE id=$0",e.Id) is string a?Unpack<Allocation>(a):null;
        var estimate=days.Values.Sum();
        var effective=estimate+(old?.Days.Values.Sum()??0);
        var remote=e.Debit??-e.Net!.Value;
        return new(e.Id,e.From,e.At,remote,e.Debit!=null,estimate,effective,remote-effective,WalletOf(e.Provider).Balance,
            count,missing,old?.Revision,expired,unsettled);
    }

    public Calibration Calibrate(string provider,Calibration expected,decimal? target,bool confirm)
    {
        Calibration? result=null;
        Write(()=>
        {
            ActiveProvider(provider);
            RequireLocal(provider);
            Require(CurrentEntry("report",expected.Id,provider),"该期间已封存");
            var e=Find<Evidence>("remote_reports",expected.Id);
            Require(e.Provider==provider);
            var current=ComparisonFor(e,out var days,default);
            Require(!current.Expired,"仅可校准含今天在内的近七个账务日");
            Require(current==expected,"对照数据已变化，请重新读取");
            var old=current.Revision==null?null:Find<Allocation>("calibrations",e.Id);
            if(old!=null)Require(old.Days.Keys.All(day=>string.CompareOrdinal(day,DayAgo(6))>=0),"原校准已超过七天");
            var undo=target==null;
            Require(undo?old!=null:target>=0 && !current.Expired && !current.Unsettled && current.Missing==0 && current.Count>0,
                "请等待分支结算，核对用量和价格覆盖");
            Require(One("SELECT 1 FROM calibrations WHERE provider=$0 AND start<$1 AND finish>$2 AND id<>$3",provider,e.At,e.From,e.Id)==null,
                "已有重叠时段，请先撤销原校准");
            var delta=undo?-old!.Days.Values.Sum():target!.Value-current.Effective;
            var w=WalletOf(provider);
            Require(w.NetSpent+delta>=0,"本地累计消费不能为负");
            result=current with {Effective=current.Effective+delta,Difference=current.Difference-delta,Balance=w.Balance-delta};
            if(!confirm)return;
            var revised=new Dictionary<string,decimal>();
            if(!undo)
            {
                // Allocate only into wallet days. No request, model or branch is repriced.
                decimal left=target!.Value;
                foreach(var (day,amount) in days)
                {
                    var part=day==days.Last().Key?left:current.Estimate>0?Math.Min(left,target.Value*(amount/current.Estimate)):0;
                    left-=part;
                    revised[day]=part-amount;
                }
            }
            foreach(var day in revised.Keys.Union(old?.Days.Keys.AsEnumerable()??[]))
            {
                var change=revised.GetValueOrDefault(day)-(old?.Days.GetValueOrDefault(day)??0);
                Dirty(day,"","",provider,"",0);
                if(change!=0)Move(new(Id(),provider,day,"本地消费校准",-change,Note:$"{Local(e.From,Settings.Offset):MM-dd HH:mm} 至 {Local(e.At,Settings.Offset):MM-dd HH:mm}"+(undo?" · 撤销":""),At:Now,BalanceDelta:-change));
            }
            if(undo)Run("DELETE FROM calibrations WHERE id=$0",e.Id);
            else Run("INSERT OR REPLACE INTO calibrations VALUES($0,$1,$2,$3,$4)",e.Id,provider,e.From,e.At,Pack(new Allocation(Id(),revised)));
            SaveWallet(provider,w with {SpendingCorrection=w.SpendingCorrection+delta,Adjust=w.Adjust-delta});
        });
        return result!;
    }
}
