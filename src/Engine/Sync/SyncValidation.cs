using System.Globalization;
using static Deck.Rules;
using static Deck.SyncFormat;

namespace Deck;

internal static class SyncValidation
{
    internal const string Commits="commits";
    internal static string ManifestPath(SyncManifest m)=>ManifestPath(m.Device,m.Lineage,m.Sequence,m.CommitId);
    internal static string ManifestPath(string device,string lineage,long sequence,string id)=>
        $"{Commits}/{device}-{lineage}-{sequence:D18}-{id}.json";
    internal static string PartPath(string device,string lineage,string wallet,string month,string id)=>
        $"parts/{device}/{lineage}/{wallet}-{month}-{id}.json";
    internal static (string Device,string Lineage,long Sequence,string Id) ParseName(string name)
    {
        Require(name.EndsWith(".json",StringComparison.Ordinal) && name.Length==122,"无效的同步清单路径");
        var parts=name[..^5].Split('-');
        Require(parts.Length==4 && ValidId(parts[0]) && ValidId(parts[1]) && ValidId(parts[3]) && parts[2].Length==18 &&
            parts[2].All(char.IsAsciiDigit),"同步清单标识异常");
        var sequence=long.Parse(parts[2],CultureInfo.InvariantCulture);
        Require(sequence>0,"同步序号无效");
        return (parts[0],parts[1],sequence,parts[3]);
    }

    internal static void WalletIdentity(CloudWallet wallet,long now)
    {
        Require(ValidId(wallet.WalletId) && ValidId(wallet.PeriodId) && ValidAlias(wallet.Alias) &&
            wallet.Mode is "remote" or "local" && wallet.Unit is "CNY" or "USD" &&
            wallet.Offset is >=-720 and <=840 && wallet.Offset%15==0 && wallet.ObservedAt>=0 && wallet.ObservedAt<=now+300000 &&
            (wallet.Mode=="remote"?ValidId(wallet.AccountRef) && wallet.Cutoff>=0 && wallet.Cutoff<=now+300000:
                wallet.AccountRef==null && wallet.Balance==null && wallet.Scale==null) &&
            (wallet.Balance==null?wallet.ObservedAt==0:wallet.ObservedAt>=wallet.Cutoff) &&
            (wallet.Scale==null || decimal.TryParse(wallet.Scale,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var scale) && scale>0),"钱包标识、模式或读数异常");
        if(wallet.Hint is {} hint)
            Require(wallet.Mode=="remote" && hint.Kind is "New API" or "sub2api 账户" &&
                hint.User is {Length:>0 and <=20} && hint.User.All(char.IsAsciiDigit) && hint.User.Any(c=>c!='0') &&
                hint.Site is {Length:>0 and <=512} && Ledger.Site(hint.Kind,hint.Site)==hint.Site,"站点配对标识异常");
    }

    internal static void Manifest(SyncManifest m,string space,string path,long now)
    {
        Require(m.Schema is >=1 and <=SyncFormat.Schema && (m.Schema>=2 || m.Pricing==null),"同步格式不支持，请升级客户端");
        Require(m.Space==space && ValidId(m.Device) && ValidId(m.Lineage) && ValidId(m.CommitId) &&
            m.Sequence>0 && (m.Sequence==1?m.Parent==null:ValidId(m.Parent) && m.Parent!=m.CommitId) && ManifestPath(m)==path &&
            ValidAlias(m.Alias) && m.GeneratedAt>=0 && m.GeneratedAt<=now+300000,"清单与同步空间不匹配");
        Require(m.Wallets is {Length:<=256} && m.Files is {Length:<=5000} &&
            m.Wallets.All(w=>w!=null) && m.Files.All(f=>f!=null) &&
            m.Wallets.DistinctBy(w=>w.WalletId).Count()==m.Wallets.Length &&
            m.Files.DistinctBy(f=>(f.WalletId,f.Slot)).Count()==m.Files.Length &&
            m.Files.GroupBy(f=>(f.WalletId,f.Month)).All(g=>g.Count()==1 || g.All(f=>f.Segment!=null)),"同步索引重复或过大");
        foreach(var wallet in m.Wallets)
        {
            WalletIdentity(wallet,now);
            Require(wallet.CoveredCredit>=0 && wallet.CoveredSpend>=0 && wallet.Values is {Length:>0 and <=4096} &&
                wallet.Values.All(x=>x!=null) && wallet.Values.DistinctBy(x=>x.Id).Count()==wallet.Values.Length,"共享金额版本异常");
            foreach(var field in wallet.Values)
            {
                Require(ValidId(field.Id) && field.Field is "opening" or "pastCredit" or "pastSpent" or "adjustment" or "correction" &&
                    (field.Field is not ("pastCredit" or "pastSpent") || field.Amount>=0) && field.Parents is {Length:<=64} &&
                    (field.Through==null?field.Target==null:field.Target!=null && field.Field=="adjustment" &&
                        DateOnly.TryParseExact(field.Through,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _) &&
                        string.CompareOrdinal(field.Through,Day(now,wallet.Offset))<0) &&
                    field.Parents.Distinct().Count()==field.Parents.Length && field.Parents.All(id=>id!=field.Id && ValidId(id)),"共享字段异常");
            }
            SharedMerge.Validate(wallet);
        }
        if(m.Pricing is {} pricing)Require(ValidId(pricing.Id) && pricing.UploadedAt>=0 && pricing.UploadedAt<=m.GeneratedAt+300000 && pricing.Bytes is {Length:>0 and <=64} &&
            pricing.Bytes.All(size=>size is >0 and <=MaxPart),"计价快照索引无效");
        foreach(var file in m.Files)
        {
            Require(file.Revision>0 && file.Bytes is >0 and <=MaxPart && file.Path is {Length:>37 and <=200} &&
                (file.Segment==null || file.Segment.Length==2 && DateOnly.TryParseExact(file.Slot,"yyyy-MM-dd",
                    CultureInfo.InvariantCulture,DateTimeStyles.None,out _)) &&
                (file.WalletId=="unassigned" || file.WalletId=="usage" && m.Schema>=2 || m.Wallets.Any(w=>w.WalletId==file.WalletId)) &&
                DateOnly.TryParseExact(file.Month+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _),
                "同步分片索引无效");
            var partId=file.Path[^37..^5];
            Require(ValidId(partId) && file.Path==PartPath(m.Device,m.Lineage,file.WalletId,file.Slot,partId),"同步分片路径无效");
        }
    }

    internal static void Part(MonthPart p,SyncManifest m,PartRef file)
    {
        Require(p.Schema is >=1 and <=SyncFormat.Schema && p.Schema<=m.Schema && p.Space==m.Space && p.Device==m.Device && p.Lineage==m.Lineage &&
            p.Month==file.Month && p.WalletId==file.WalletId && p.Days is {Length:>0 and <=62} &&
            p.Days.All(d=>d!=null) && p.Days.DistinctBy(d=>(d.Day,d.Stream)).Count()==p.Days.Length,"日数据范围不匹配");
        var state=m.Wallets.SingleOrDefault(w=>w.WalletId==p.WalletId);
        foreach(var d in p.Days)
        {
            Require(d.WalletId==p.WalletId && d.Day.StartsWith(p.Month+"-",StringComparison.Ordinal) &&
                DateOnly.TryParseExact(d.Day,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _) &&
                d.Revision==file.Revision && (file.Segment==null || d.Day==file.Slot) && d.Through>=0 && d.Through<=m.GeneratedAt+300000 && d.Offset is >=-720 and <=840 &&
                !d.Rows.IsDefault && d.Rows.Length<=5000 && (state==null || d.Offset==state.Offset),"日数据日期或修订无效");
            if(d.Speeds is {} speeds)
                Require(p.Schema>=3 && d.Stream=="usage" && p.WalletId is "usage" or "unassigned" &&
                    speeds.Length<=15000 && speeds.All(v=>v!=null && Rules.Sources.Contains(v.Source) &&
                    (!v.IncludesUnassigned || p.WalletId=="usage" && v.Provider==null && v.Group==null) &&
                    DayBreakdown.Name(v.Model) && (v.Provider==null || p.WalletId=="usage" && v.Provider.Length<=275 && !v.Provider.Any(char.IsControl)) &&
                    (v.Group==null || v.Provider!=null && v.Group.Length<=560 && !v.Group.Any(char.IsControl)) &&
                    v.Samples>=0 && v.Missing>=0 && (v.Samples>0)==(v.Tps!=null) && v.Tps is not <0 &&
                    v.Basis is "生成计时" or "请求估算" or "分钟粗估"),"日速度统计无效");
            if(d.Stream=="usage")
            {
                Require(d.PeriodId=="all" && d.Money==null && d.Deleted==d.Rows.IsEmpty &&
                    d.Rows.All(x=>x!=null) && d.Rows.DistinctBy(x=>(x.Source,x.Model,x.History,x.Report?.Unit,x.Report?.Provider,x.Report?.Group)).Count()==d.Rows.Length,"重复用量维度或删除标记无效");
                foreach(var row in d.Rows)
                {
                    Usage(row,state?.Unit);
                    if(row.Report is {} report)
                    {
                        Require(p.Schema>=3 && (p.WalletId=="usage" || report.Provider=="" && report.Group==""),
                            "分片包含未授权的报表维度");
                        report.Validate(row,state?.Unit);
                    }
                }
                continue;
            }
            Require(state!=null && d.PeriodId==state.PeriodId && d.Stream==state.Mode+"Day" &&
                d.Rows.IsEmpty && d.Deleted==(d.Money==null),"未知资金流");
            if(d.Money is {} cash)Require(cash.Unit==state!.Unit && cash.Credit>=0 && cash.Gift>=0 && cash.Pending>=0 &&
                (cash.DefaultCredit==0 || p.Schema>=4 && d.Stream=="remoteDay" && cash.DefaultCredit>0 &&
                    cash.DefaultCredit<=cash.Credit && !cash.IncomeComplete) &&
                cash.Spent>=0 && cash.Pending<=cash.Spent && cash.Missing>=0 && cash.Refund>=0 && cash.Unclassified>=0 && cash.Estimate>=0 && cash.Actual is not <0 &&
                (d.Stream=="remoteDay"?cash.Spent==0 && cash.Pending==0 && cash.Correction==0 && cash.Adjustment==0:
                    cash.Actual==null && cash.Unclassified==0) &&
                ValidCoverage(d,cash,state,m.GeneratedAt) &&
                cash.Paid.All(x=>x.Key is "CNY" or "USD" && x.Value>=0) && cash.Basis.Length<=30,"不支持的日金额");
            if(d.Money?.Entries is {} entries)
                Require(p.Schema>=2 && d.Stream=="localDay" && entries.Length<=10000 && entries.All(e=>e!=null &&
                    e.At>=0 && e.At<=m.GeneratedAt+300000 && e.Credit>=0 && e.Paid is not <0 &&
                    e.Unit is null or "CNY" or "USD" && (e.Paid==null || e.Unit!=null) &&
                    (e.Kind is "入账" or "远程充值" or "远程赠送" or "远程混合"
                        ?e.Amount>0 && e.Credit<=e.Amount
                        :e.Credit==0 && e.Paid==null && e.Unit==null && e.Kind is "校准" or "本地消费" or "消费调整"
                            or "本地消费校准" or "历史充值更正" or "历史消费更正" or "消费总额更正" or "累计消费更正" or "实扣退款核销")),
                    "钱包流水无效");
        }
    }

    static bool ValidCoverage(CloudDay day,DayMoney cash,CloudWallet wallet,long generated)
    {
        if(!cash.Complete && !cash.IncomeComplete)return true;
        if(day.Stream!="remoteDay" || !day.Official)return false;
        var date=DateTime.ParseExact(day.Day,"yyyy-MM-dd",CultureInfo.InvariantCulture);
        var start=new DateTimeOffset(date,TimeSpan.FromMinutes(day.Offset)).ToUnixTimeMilliseconds();
        var end=start+86400000;
        return wallet.Cutoff<start && generated>=end &&
            (!cash.Complete || cash.Actual!=null && cash.Basis=="实扣" && day.Through>=end) &&
            (!cash.IncomeComplete || cash.Unclassified==0 && day.Through>=end-1);
    }

    static void Usage(UsageNumbers row,string? unit)
    {
        Require(Rules.Sources.Contains(row.Source) && row.Model.Length<=256 && !row.Model.Any(char.IsControl) &&
            row.Requests>0 && row.Input>=0 && row.Output>=0 && row.Read>=0 && row.Read<=row.Covered && row.Covered<=row.Input &&
            row.CacheSamples>=0 && row.CacheSamples<=row.Requests && row.UnknownPrice>=0 && row.UnknownPrice<=row.Requests &&
            row.Cost.All(p=>p.Key is "USD" or "CNY" && (unit==null || p.Key==unit) && p.Value>=0) &&
            row.Written>=0 && row.Written<=row.Input-row.Read && row.WriteSamples>=0 && row.WriteSamples<=row.Requests &&
            row.Compact>=0 && row.Compact<=row.Requests && row.Breaks>=0 && row.Classified>=0 && row.LargeMisses>=0 &&
            row.TimedMilliseconds>=0 && row.EstimatedMilliseconds>=0 && row.OccupiedMinutes is >=0 and <=1000000 &&
            row.TimedOutput>=0 && row.EstimatedOutput>=0 && row.UntimedOutput>=0,"用量计数超出范围");
        Require(row.Input<=long.MaxValue-row.Output &&
            row.TimedMilliseconds<=long.MaxValue-row.EstimatedMilliseconds-row.OccupiedMinutes*60000 &&
            row.TimedOutput<=row.Output && row.EstimatedOutput<=row.Output-row.TimedOutput &&
            row.UntimedOutput<=row.Output-row.TimedOutput-row.EstimatedOutput,"用量合计超出范围");
    }
}
