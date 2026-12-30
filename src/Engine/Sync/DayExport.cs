using static Deck.Rules;
using static Deck.SyncFormat;
using System.Globalization;

namespace Deck;

public sealed partial class Ledger
{
    public bool HasSyncPending
    {
        get
        {
            lock(gate)return syncSpace!=null && (SyncLinks().Any(PendingBook) || One("""
                SELECT 1 FROM sync_dirty WHERE space=$0
                UNION ALL SELECT 1 FROM dirty d WHERE (d.provider='' AND $1) OR (d.provider<>'' AND $2) OR
                    EXISTS(SELECT 1 FROM sync_link l WHERE l.space=$0 AND l.provider=d.provider AND NOT coalesce(json_extract(l.data,'$.modern'),0))
                UNION ALL SELECT 1 FROM staged s WHERE (s.provider='' AND $1) OR (s.provider<>'' AND $2) OR
                    EXISTS(SELECT 1 FROM sync_link l WHERE l.space=$0 AND l.provider=s.provider AND NOT coalesce(json_extract(l.data,'$.modern'),0))
                LIMIT 1
                """,syncSpace,SyncOwner().Settings.Unassigned,SyncOwner().Settings.DailyUsage)!=null);
        }
    }
    public SyncDirty[] PendingSync()
    {
        lock(gate)return Rows("SELECT revision,wallet,month FROM sync_dirty WHERE space=$0 ORDER BY revision",syncSpace)
            .Select(r=>new SyncDirty((long)r[0]!, (string)r[1]!, (string)r[2]!)).ToArray();
    }

    public MonthPart ExportMonth(string walletId,string month,CancellationToken cancel=default)
    {
        lock(gate)
        {
            var owner=SyncOwner();
            var link=walletId=="usage" && owner.Settings.DailyUsage?UsageLink():
                walletId=="unassigned" && owner.Settings.Unassigned?UnassignedLink():
                SyncLinks().SingleOrDefault(x=>!x.Modern && x.WalletId==walletId)??throw new InvalidDataException("该钱包未授权同步");
            var first=DateOnly.ParseExact(month+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture);
            var start=month+"-01";
            var until=first.AddMonths(1).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            var list=new List<CloudDay>();
            var aligns=AccountingDayAlignment(link.Offset);
            var model=owner.Settings.Models?"model":"''";
            var publication=StreamRows("""
                SELECT p.day,p.revision,p.through,p.official FROM progress p
                WHERE p.day>=$0 AND p.day<$1 AND (
                    EXISTS(SELECT 1 FROM published u WHERE u.day=p.day AND (CASE WHEN $4='usage' THEN u.provider<>'' ELSE u.provider=$2 END) AND u.hour=-1)
                    OR ($4 IN ('usage','unassigned') AND EXISTS(SELECT 1 FROM speed_daily v
                        WHERE v.day=p.day AND (v.provider<>'')=($4='usage')))
                    OR EXISTS(SELECT 1 FROM sync_sent_day s WHERE s.space=$3 AND s.wallet=$4 AND s.day=p.day AND s.commitId IS NULL))
                ORDER BY p.day
                """,cancel,start,until,link.Provider,owner.Space,walletId);
            foreach(var row in publication)
            {
                var day=(string)row[0]!;
                var rows=StreamRows($"""
                    SELECT source,{model} AS grouped,history,data FROM published
                    WHERE (CASE WHEN $2='usage' THEN provider<>'' ELSE provider=$0 END)
                        AND day=$1 AND hour=-1 ORDER BY source,grouped,history
                    """,cancel,link.Provider,day,walletId);
                var independent=walletId is "usage" or "unassigned";
                var usage=independent?ReportDay(day,walletId,owner.Settings,cancel):DailyRows.Project(rows);
                var speeds=independent?ReportSpeeds(day,walletId=="usage",owner.Settings,cancel):null;
                list.Add(new(walletId,"all",day,"usage",(long)row[1]!, (long)row[2]!,link.Offset,(long)row[3]! ==1 && aligns(day),
                    usage.IsEmpty,usage,Speeds:speeds));
            }
            if(link.Mode=="usage" && WithdrawnMonth(walletId,month))
                list=list.Select(d=>d with {Rows=[],Speeds=null,Deleted=true}).ToList();
            if(link.Mode!="usage")AddMoneyDays(list,link,start,until,aligns,cancel);
            var schema=list.Any(d=>d.Money?.DefaultCredit>0)?4:3;
            return new(schema,owner.Space,owner.Device,owner.Lineage,walletId,month,list.ToArray());
        }
    }

    // A date may include records from both sides of an offset change, even if the user
    // has already moved the clock back. Preserve the recorded date but do not claim full coverage.
    Func<string,bool> AccountingDayAlignment(int offset)
    {
        var zones=Rows("""
            SELECT cast(substr(k,6) AS INTEGER) AS stamp,v FROM config WHERE k LIKE 'zone:%' ORDER BY stamp
            """);
        if(zones.Count==0)return static _=>true;
        var mixed=new List<(string From,string Until)>();
        for(int i=0;i<zones.Count;i++)
        {
            var actual=Unpack<int>(zones[i][1]);
            if(actual==offset)continue;
            var from=Day((long)zones[i][0]!,Math.Min(actual,offset));
            var until=i+1<zones.Count?Day((long)zones[i+1][0]!-1,Math.Max(actual,offset)):"9999-12-31";
            mixed.Add((from,until));
        }
        return day=>!mixed.Any(z=>string.CompareOrdinal(day,z.From)>=0 && string.CompareOrdinal(day,z.Until)<=0);
    }

    void AddMoneyDays(List<CloudDay> list,SyncLink link,string start,string until,Func<string,bool> aligns,CancellationToken cancel)
    {
        var state=Period(link.Provider);
        if(state.Replica)return;
        Require(state.Id==link.LocalPeriod && state.Offset==link.Offset,"钱包期间或时区已变化，请重新关联");
        var today=Day(Now,link.Offset);
        var cutoff=Math.Max(state.Start,link.Cutoff??state.Start);
        var firstDay=state.Remote?Day(cutoff,link.Offset):"";
        if(string.CompareOrdinal(start,firstDay)<0)start=firstDay;
        var details=link.Backup && !state.Remote;
        foreach(var row in StreamRows("""
            WITH dates AS (SELECT day FROM wallet_day WHERE period=$0 AND day>=$1 AND day<$2
                UNION SELECT day FROM wallet_entry WHERE $3 AND period=$0 AND kind='movement' AND day>=$1 AND day<$2)
            SELECT d.day,coalesce(w.revision,1),w.data FROM dates d LEFT JOIN wallet_day w
                ON w.period=$0 AND w.day=d.day ORDER BY d.day
            """,cancel,state.Id,start,until,details))
        {
            var day=(string)row[0]!;
            var d=row[2]==null?new WalletDay():Unpack<WalletDay>(row[2]);
            Charge? actual=null;
            if(day==firstDay && cutoff>state.Start)
            {
                d=SharedOpeningDay(state,day,cutoff,d,cancel);
                actual=PeriodCharge(state,cutoff+1,Math.Min(Now+1,Midnight(day,link.Offset)+86400000),cancel);
            }
            else if(state.Remote)actual=PeriodDay(state,day,cancel)?.Expense;
            var closed=string.CompareOrdinal(day,today)<0 && aligns(day);
            var full=closed && state.Remote && cutoff<Midnight(day,link.Offset);
            var entries=details?PostingsFor(state.Id,day,cancel):null;
            var money=new DayMoney(link.Unit,d.Credit,d.Gift,d.Spent,d.Pending,d.Adjustment,d.Correction,
                d.Missing,d.Paid??[],actual?.Amount,d.Refund,d.Unclassified,actual?.Source??"本地消费",
                full && actual?.Source=="实扣",d.Estimate,full && d.IncomeComplete,entries,d.DefaultCredit);
            var deleted=entries is not {Length:>0} && d.Requests==0 && d.Credit==0 && d.Gift==0 && d.Adjustment==0 && d.Correction==0 &&
                d.Spent==0 && d.Pending==0 && d.Refund==0 && d.Unclassified==0 && actual?.Amount==null;
            list.Add(new(link.WalletId,link.PeriodId,day,state.Remote?"remoteDay":"localDay",
                (long)row[1]!,Math.Max(d.Through,actual?.Through??0),link.Offset,closed,deleted,[],deleted?null:money));
        }
    }
}
