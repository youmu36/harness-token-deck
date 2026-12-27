using System.Globalization;
using System.Text.Json;
using static Deck.Rules;
using static Deck.RemoteJson;

namespace Deck;

// The ledger has one accounting offset. Never silently shift a remote time range.
internal static class SiteSchedule
{
    internal static void CheckZone(string? zone,int offset)
    {
        var minutes=zone switch
        {
            "Asia/Shanghai" or "Asia/Hong_Kong" or "Asia/Singapore" or "Asia/Taipei" or "UTC+8" or "+08:00"=>480,
            "Asia/Tokyo" or "Asia/Seoul"=>540,
            "Etc/UTC" or "UTC" or "GMT"=>0,
            _=>int.MinValue
        };
        Require(minutes==offset,"计价时区缺失或与账务时间不一致，请手动核对");
    }

    internal static Quote FromHours(Quote quote,HashSet<int> slots,Rates peak)
    {
        var days=slots.Select(s=>s/24+1).Distinct().Order().ToArray();
        var hours=slots.Select(s=>s%24).Distinct().Order().ToArray();
        Require(slots.Count>0 && slots.Count==days.Length*hours.Length,"各日峰谷时段不同，请手动核对");
        return quote with {Peak=peak,Weekdays=days,Hours=hours};
    }

    internal static Quote TimedFactor(Quote quote,decimal factor)
    {
        if(quote.Above!=null)return quote with {Peak=null,PeakFactor=factor};
        return quote with {Peak=quote.Prices.Scale(factor)};
    }

    static int Minute(string? value)
    {
        if(value is "24:00" or "24:00:00")return 1440;
        Require(TimeOnly.TryParseExact(value,["HH:mm","HH:mm:ss","H:mm"],CultureInfo.InvariantCulture,DateTimeStyles.None,out var time)
            && time.Second==0,"峰谷边界需精确到分钟");
        return time.Hour*60+time.Minute;
    }

    internal static Quote FromPeriods(Quote quote,JsonElement time,int offset)
    {
        CheckZone(Text(time,"timezone"),offset);
        if(!time.TryGetProperty("periods",out var periods) || periods.ValueKind!=JsonValueKind.Array)
            throw new InvalidDataException("缺少分时价格区间");
        if(periods.GetArrayLength()==0)return quote;
        Require(periods.GetArrayLength()<=24,"分时区间过多，请手动核对");
        bool weekdays=time.TryGetProperty("weekdays_only",out var days) && days.GetBoolean();
        var slots=new HashSet<int>();
        decimal? multiplier=null;
        foreach(var period in periods.EnumerateArray())
        {
            var start=Minute(Text(period,"start_time"));
            var end=Minute(Text(period,"end_time"));
            var factor=SiteCatalogParser.Number(period,"multiplier")??throw new InvalidDataException("缺少分时倍率");
            Require(start<1440 && end!=start && (multiplier==null || multiplier==factor),"峰谷时段无效或含多个倍率");
            multiplier=factor;
            if(periods.GetArrayLength()==1 && !weekdays && start!=end%1440)
                return TimedFactor(quote,factor) with {StartMinute=start,EndMinute=end%1440};
            Require(start%60==0 && end%60==0,"多个峰谷区间需使用整点");
            for(var day=0;day<(weekdays?5:7);day++)
                for(var h=0;h<24;h++)
                    if(start<end?h*60>=start && h*60<end:h*60>=start || h*60<end)slots.Add(day*24+h);
        }
        return TimedFactor(FromHours(quote,slots,quote.Prices),multiplier!.Value);
    }
}
