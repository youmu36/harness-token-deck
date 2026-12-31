using static Deck.Rules;
namespace Deck;

public record ActualInput(long From,long Until,decimal Actual);
public record Charge(decimal? Amount,string Source,long? Through=null);
public record DiaryEntry(string Day, decimal? Estimate, Charge Expense,long Missing,decimal Income,decimal Gift,decimal Change,decimal Refund,decimal? Local,decimal Pending=0,decimal Other=0,decimal SuspectedOtherDevice=0);

public sealed partial class Ledger
{
    void StoreActual(Reconciliation entry) =>
        Run("INSERT INTO actuals VALUES($0,$1,$2,$3,$4)",entry.Id,entry.Provider,entry.From,entry.Until,Pack(entry));

    public Reconciliation Reconcile(string provider,long from,long until,decimal actual,bool confirm) =>
        ImportActuals(provider,[new(from,until,actual)],confirm).Single();
    public Reconciliation[] ImportActuals(string provider,ActualInput[] records,bool confirm)
    {
        var processed=new List<Reconciliation>();
        Write(()=>
        {
            ActiveProvider(provider);
            var period=Period(provider);
            Require(!period.Replica,"该云钱包为只读副本");
            Require(records.Length is >0 and <=500,"每批限 1 至 500 行");
            long previous=-1;
            foreach(var row in records.OrderBy(x=>x.From))
            {
                var (from,until,actual)=row;
                Require(from<until && until<=Now && actual>=0 && from>=0,"请检查对账时间和实扣");
                Require(from>period.Start,"区间跨越钱包开账时间，请按期间拆分");
                Require(from>=previous,"批次内实扣区间重叠");
                previous=until;
                var id=Pack(new{provider,from,until});
                if(One("SELECT data FROM actuals WHERE id=$0",id) is string old)
                {
                    var existing=Unpack<Reconciliation>(old);
                    Require(existing.Actual==actual,"该区间已导入不同的实扣");
                    processed.Add(existing);continue;
                }
                Require(One("SELECT 1 FROM actuals WHERE provider=$0 AND start<$1 AND finish>$2 LIMIT 1",provider,until,from)==null,"实扣区间重叠");
                decimal? estimate=null;long missing=0;
                foreach(var r in StreamRows("SELECT amount FROM facts WHERE provider=$0 AND at>=$1 AND at<$2 AND branch IS NOT NULL",default,provider,from,until))
                {
                    if(r[0] is string a) estimate=(estimate??0)+decimal.Parse(a,System.Globalization.CultureInfo.InvariantCulture);
                    else missing++;
                }
                if(string.CompareOrdinal(Day(from,Settings.Offset),DayAgo(7))<0) { estimate=null;missing=-1; }
                var entry=new Reconciliation(id,provider,from,until,actual,estimate,missing,Day(from,Settings.Offset));
                if(confirm)
                {
                    StoreActual(entry);
                    TagEntry("actual",entry.Id,provider,entry.Day,until-1);
                    Revise(provider);
                    SaveDay(period.Id,entry.Day,DayOf(period.Id,entry.Day));
                }
                processed.Add(entry);
            }
        });
        return processed.ToArray();
    }
    public Reconciliation[] Reconciliations(string provider,int page=0,CancellationToken cancel=default)
    {
        lock(gate) return StreamRows("SELECT a.data FROM actuals a JOIN wallet_entry e ON e.kind='actual' AND e.id=a.id JOIN wallet_state s ON s.activePeriod=e.period WHERE a.provider=$0 ORDER BY a.start DESC LIMIT 100 OFFSET $1",cancel,provider,Math.Max(page,0)*100L)
            .Select(r=>Unpack<Reconciliation>(r[0])).ToArray();
    }
    public void Refund(string id,decimal expected,decimal amount)
    {
        Write(()=>
        {
            var entry=Find<Reconciliation>("actuals",id);
            ActiveProvider(entry.Provider);
            Require(CurrentEntry("actual",entry.Id,entry.Provider),"该实扣已经封存");
            var period=Period(entry.Provider);
            Require(!period.Replica && entry.Actual-amount>=CoveredExpense(period.Id,id),"退款超出尚未覆盖的实扣金额");
            Require(amount>=0 && amount<=entry.Actual && expected==entry.Refund && amount!=expected,"请核对已退款金额与原实扣");
            Run("UPDATE actuals SET data=$0 WHERE id=$1",Pack(entry with { Refund=amount }),id);
            Revise(entry.Provider);
            var d=DayOf(period.Id,entry.Day);
            SaveDay(period.Id,entry.Day,d with {Refund=d.Refund+amount-expected});
            Move(new(Id(),entry.Provider,Day(Now,Settings.Offset),"实扣退款核销",amount-expected,Note:entry.Day+" · "+entry.From,At:Now,Before:expected,After:amount));
        });
    }
    Charge Expense(string provider,string from,string last,decimal? estimate,long missing,CancellationToken cancel=default)
    {
        long now=Now,start=Midnight(from), end=Math.Min(now,Midnight(last)+86400000);
        // A sub-minute remainder is accepted only for a complete minute with no newer usage.
        long cutoff=end==now ? end/60000*60000 : end;
        bool Complete(long at)=>at==end || at>=cutoff && at>start &&
            One("SELECT 1 FROM facts WHERE provider=$0 AND branch IS NOT NULL AND at>=$1 LIMIT 1",provider,at)==null;
        var fallback=new Charge(estimate,missing>0?"本地小计":"本地估算");
        if(Period(provider).Start>=start || start>=end || One("SELECT v FROM config WHERE k LIKE 'zone:%' AND cast(substr(k,6) AS INTEGER)<=$0 ORDER BY cast(substr(k,6) AS INTEGER) DESC LIMIT 1",start) is string z && Unpack<int>(z)!=Settings.Offset ||
            One("SELECT 1 FROM config WHERE k LIKE 'zone:%' AND cast(substr(k,6) AS INTEGER)>$0 AND cast(substr(k,6) AS INTEGER)<$1 LIMIT 1",start,end)!=null) return fallback;
        // Only whole, contiguous intervals count. Never allocate a cross-day net change.
        long cursor=start;
        decimal sum=0;
        foreach(var r in StreamRows("SELECT data FROM actuals WHERE provider=$0 AND start>=$1 AND start<$2 ORDER BY start",cancel,provider,start,end))
        {
            var item=Unpack<Reconciliation>(r[0]);
            if(item.From!=cursor || item.Until>end) return fallback;
            cursor=item.Until;sum+=item.Actual-item.Refund;
        }
        if(Complete(cursor)) return new(sum,"实扣",cursor);
        if(cursor!=start) return fallback;
        // A trusted cumulative series must match both boundaries and the same account.
        if(One("SELECT 1 FROM evidence WHERE provider=$0 AND day=$1 LIMIT 1",provider,from)==null) return fallback;
        string? binding=null;
        foreach(var r in StreamRows("SELECT data FROM evidence WHERE provider=$0 AND day BETWEEN $1 AND $2 ORDER BY rowid",cancel,provider,from,Day(end,Settings.Offset)))
        {
            var e=Unpack<Evidence>(r[0]);
            if(e.At<=start || e.At>end) continue;
            if(e.From!=cursor || e.Debit==null || binding!=null && e.Binding!=binding) return fallback;
            binding=e.Binding;sum+=e.Debit.Value;cursor=e.At;
        }
        if(Complete(cursor)) return new(sum,"实扣",cursor);
        return fallback;
    }
    public record DiaryResult(DiaryEntry[] Days,bool More);
    public DiaryResult DiaryPage(string provider,int page,CancellationToken cancel,bool remote=false,int size=14)
    {
        lock(gate)
        {
            Require(page is >=0 and <=10000 && size is >=1 and <=31);
            var p=Find<Provider>("providers",provider);
            var list=new List<DiaryEntry>();
            var state=Period(provider);
            var manual=booksReady?CheckRows(state).Where(x=>x.Entry.Kind=="local" &&
                LocalRow(state.Id,x.Axis,x.Entry.Id)?.Kind=="local").ToLookup(x=>Day(x.Entry.At,state.Offset)):null;
            for(int i=0;i<size;i++)
            {
                cancel.ThrowIfCancellationRequested();
                var day=DayAgo(page*size+i);
                var entry=!LegacyJournal(state)?PeriodDay(state,day,cancel):
                    remote?RemoteDay(provider,day,cancel):LocalDay(p,day,cancel);
                if(manual!=null && manual.Contains(day))
                {
                    entry??=new DiaryEntry(day,null,new(null,"尚无实扣"),0,0,0,0,0,null);
                    var extra=manual[day].Where(x=>x.Axis=="spend").Sum(x=>x.Entry.Amount);
                    entry=entry with { Income=entry.Income+manual[day].Where(x=>x.Axis=="credit").Sum(x=>x.Entry.Amount),
                        Local=extra>0?(entry.Local??0)+extra:entry.Local };
                }
                entry=WithImportedDay(state,day,entry,cancel);
                if(entry!=null)list.Add(entry);
            }
            var before=DayAgo(page*size+size-1);
            var more=page<10000 && (remote?One("""
                SELECT 1 FROM remote_days WHERE provider=$0 AND day<$1
                UNION ALL SELECT 1 FROM actuals WHERE provider=$0 AND start<$2
                UNION ALL SELECT 1 FROM evidence WHERE provider=$0 AND day<$1 LIMIT 1
                """,provider,before,Midnight(before)):One("""
                SELECT 1 FROM movements WHERE provider=$0 AND day<$1
                UNION ALL SELECT 1 FROM buckets WHERE provider=$0 AND history=0 AND day<$1 LIMIT 1
                """,provider,before))!=null;
            more|=page<10000 && One("SELECT 1 FROM wallet_peer WHERE period=$0 AND day<$1 LIMIT 1",Period(provider).Id,before)!=null;
            return new(list.ToArray(),more);
        }
    }

    public DiaryEntry[] Diary(string provider,int page,CancellationToken cancel,bool remote=false)
        =>DiaryPage(provider,page,cancel,remote,31).Days;

    DiaryEntry? LocalDay(Provider p,string day,CancellationToken cancel)
    {
        var t=new Totals();
        foreach(var row in StreamRows("SELECT data FROM buckets WHERE provider=$0 AND day=$1 AND history=0",cancel,p.Id,day))
            t.Merge(Unpack<Totals>(row[0]));
        var moves=StreamRows("SELECT data FROM movements WHERE provider=$0 AND day=$1",cancel,p.Id,day)
            .Select(r=>Unpack<Movement>(r[0])).Where(m=>m.Kind!="实扣退款核销").ToArray();
        if(t.Count==0 && moves.Length==0)return null;
        decimal? estimate=t.Cost.TryGetValue(p.Currency,out var value)?value:null;
        var extra=moves.Where(x=>x.Kind=="补记消费").Sum(x=>-x.Amount);
        var corrected=(extra>0?(estimate??0)+extra:estimate)-moves.Where(x=>x.Kind=="本地消费校准").Sum(x=>x.Amount);
        return new(day,estimate,new(corrected,t.Unknown>0?"本地小计":"本地消费"),t.Unknown,
            moves.Sum(x=>x.Credit),moves.Sum(x=>x.Gift),
            moves.Sum(x=>x.Kind=="本地消费校准"?0:x.Kind=="校准"?x.Amount:x.BalanceDelta??0),0,corrected);
    }

    DiaryEntry? RemoteDay(string provider,string day,CancellationToken cancel,string? period=null)
    {
        decimal income=0,gift=0,pending=0,other=0,refund=0,suspected=0;
        decimal? closed=null;
        bool estimated=false,found=false;
        foreach(var row in StreamRows("""
            SELECT r.data,c.v FROM remote_days d JOIN remote_reports r USING(id)
            LEFT JOIN config c ON c.k='mark:'||d.id WHERE d.provider=$0 AND d.day=$1
            AND ($2 IS NULL OR EXISTS(SELECT 1 FROM wallet_entry x WHERE x.kind='report' AND x.id=r.id AND x.period=$2))
            """,cancel,provider,day,period))
        {
            var e=Unpack<Evidence>(row[0]);
            if(e.Kind=="静默汇总")
            {
                estimated|=e.Debit==null;
                var spent=e.Debit??-e.Net??0;
                closed=(closed??0)+spent;
                if(WithDeviceHint(e,cancel).SuspectedOtherDevice==true)suspected+=spent;
                found=true;
            }
            else if(e.Kind is "远程到账" or "历史净增加" && e.Net is decimal amount)
            {
                var mark=row[1]==null?null:Unpack<Marker>(row[1]);
                found=true;
                switch(mark?.Kind)
                {
                    case null:pending+=amount;break;
                    case "充值":income+=amount;break;
                    case "赠送":gift+=amount;break;
                    case "混合":income+=mark.Credit;gift+=amount-mark.Credit;break;
                    case "关联":
                        if(One("SELECT data FROM movements WHERE provider=$0 AND id=$1",provider,mark.Link) is string data)
                        {
                            var linked=Unpack<Movement>(data);
                            income+=linked.Credit;gift+=linked.Gift;
                        }
                        else pending+=amount;
                        break;
                    case "退款":refund+=amount;break;
                    default:other+=amount;break;
                }
            }
        }
        // Prefer continuous full-day evidence. Never add a summary and its underlying debits.
        var actual=period==null?Expense(provider,day,day,null,0,cancel):new Charge(null,"暂无结算");
        if(actual.Amount==null && !found)return null;
        if(actual.Amount==null)actual=new(closed,closed==null?"暂无结算":estimated?"含余额推算":"已结区间");
        return new(day,null,actual,0,income,gift,0,refund,null,pending,other,suspected);
    }
}
