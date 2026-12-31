using static Deck.RemoteJson;
using System.Text.Json;
using System.Globalization;
using static Deck.Rules;
namespace Deck;

public record Deposit(string Reference,long At,decimal Amount,string Proof,decimal Bonus=0,decimal? Paid=null,
    string? Unit=null,bool Review=false,string? OtherReference=null,string? OrderNumber=null)
{
    internal IEnumerable<string> References()=>new[]{Reference,OtherReference,OrderNumber}.OfType<string>().Distinct();
}
public record ReceiptBatch(string Account,Deposit[] Items,string State);

public sealed partial class RemoteClient
{
    // Keep order DTO parsing separate from balance and pricing APIs. Reject exponents,
    // locale separators and values which would lose fractional precision.
    internal static decimal? ReceiptAmount(JsonElement row,string name)
    {
        if(!row.TryGetProperty(name,out var field) || field.ValueKind==JsonValueKind.Null)return null;
        var text=field.ValueKind switch
        {
            JsonValueKind.Number=>field.GetRawText(),
            JsonValueKind.String=>field.GetString()!,
            _=>""
        };
        var unsigned=text.AsSpan(text.StartsWith('-')?1:0);
        if(unsigned.Length is >0 and <=29 && text.Count(char.IsAsciiDigit)<=28 &&
            char.IsAsciiDigit(unsigned[0]) && char.IsAsciiDigit(unsigned[^1]) &&
            unsigned.IndexOfAnyExcept("0123456789.")<0 &&
            decimal.TryParse(text,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,out var value))return value;
        throw new InvalidDataException("订单金额格式异常");
    }
    static decimal RequiredAmount(JsonElement row,string name)=>ReceiptAmount(row,name)??
        throw new InvalidDataException("订单缺少到账额度");

    // A truncated page, wrong owner or inconsistent response is never a complete batch.
    async Task<List<JsonElement>> Orders(Binding b,string path,bool sub,CancellationToken cancel,int pages)
    {
        var result=new List<JsonElement>();
        HashSet<long> ids=[];
        int? total=null;
        for(int page=1;page<=pages;page++)
        {
            var raw=await Read(b,path+(sub?"?page=":"?p=")+page+"&page_size=100",true,cancel);
            var data=sub?SubData(raw):Data(raw);
            bool legacy=data.ValueKind==JsonValueKind.Array;
            var items=legacy?data:data.GetProperty("items");
            var size=legacy?items.GetArrayLength():data.GetProperty("total").GetInt32();
            Require(size>=0 && (total==null || total==size),"订单分页不完整");
            total=size;
            if(!legacy && data.TryGetProperty("page",out var n))Require(n.GetInt32()==page,"订单分页不完整");
            foreach(var row in items.EnumerateArray())
            {
                var id=row.GetProperty("id").GetInt64();
                Require(id>0 && ids.Add(id),"订单凭据重复");
                result.Add(row);
            }
            // Recent scans only claim evidence for identified orders, never full coverage.
            if(result.Count==total || pages==1 && result.Count<total && result.Count>0)return result;
            Require(items.GetArrayLength()>0 && result.Count<total,"订单分页不完整");
        }
        throw new InvalidDataException("订单分页不完整");
    }

    // A deployment may keep older successful top-ups only in its common log. Use the same
    // identity as the web import, never a mutable row number or the payment as face value.
    async Task<Deposit[]> RecentLog(Binding account,long from,long until,CancellationToken cancel)
    {
        var data=Data(await Read(account,$"/api/log/self?type=1&p=1&page_size=100&start_timestamp={from/1000}&end_timestamp={until/1000}",true,cancel));
        var items=data.GetProperty("items");
        Require(data.GetProperty("total").GetInt32()==items.GetArrayLength() && items.GetArrayLength()<=100,"订单分页不完整");
        var counts=new Dictionary<string,int>();
        var result=new List<Deposit>();
        foreach(var item in items.EnumerateArray())
        {
            Require(item.GetProperty("user_id").GetRawText()==account.User,"订单账户不符");
            var at=checked(item.GetProperty("created_at").GetInt64()*1000);
            if(at<=from || at>until)continue;
            if(Money(item,"type")!=1)return [];
            var row=PageEvidence.Log(at,"充值",Text(item,"content")??"",null);
            if(row is not {Kind:"credit",Amount:>0})return [];
            var key=ReceiptKey(row,counts);
            result.Add(new(key,at,row.Amount.Value,"充值日志与账户到账一致"));
        }
        return result.ToArray();
    }

    internal static string ReceiptKey(ReceiptRow row,Dictionary<string,int> counts)
    {
        var key=$"{row.Source}:{row.At}:"+(row.Amount?.ToString("G29",CultureInfo.InvariantCulture)??"");
        var index=counts[key]=counts.GetValueOrDefault(key)+1;
        return row.Reference??key+":"+index;
    }

    public async Task<ReceiptBatch> Deposits(Binding b,Reading reading,long from,CancellationToken cancel,int pages=10)
    {
        Require(pages is >0 and <=10 && b.Currency=="USD" && b.Kind is "New API" or "sub2api 账户");
        using var timeout=TimeoutFor(cancel);
        var ct=timeout.Token;
        var list=new List<Deposit>();
        bool InRange(long at)=>at>from && at<=reading.At;
        if(b.Kind=="New API")
        {
            Require(reading.Scale>0 && b.User!=null);
            var ordersPage=await Orders(b,"/api/user/topup/self",false,ct,pages);
            var allowLogs=true;
            foreach(var item in ordersPage)
            {
                if(!string.Equals(Text(item,"status"),"success",StringComparison.OrdinalIgnoreCase))
                {
                    if(Text(item,"status") is not ("pending" or "failed" or "expired"))allowLogs=false;
                    continue;
                }
                Require(item.GetProperty("user_id").GetRawText()==b.User,"订单账户不符");
                var time=checked(item.GetProperty("complete_time").GetInt64()*1000);
                if(!InRange(time))continue;
                var raw=RequiredAmount(item,"amount");
                // The subscription mirror has amount=0 even for Stripe.
                if(raw==0 || Text(item,"order_type")=="subscription")continue;
                var channel=Text(item,"payment_provider")?.ToLowerInvariant();
                if(string.IsNullOrEmpty(channel) && Text(item,"payment_method") is "epay" or "waffo" or "stripe" or "creem")
                    channel=Text(item,"payment_method");
                var trade=Name(Text(item,"trade_no"));
                var amount=channel switch
                {
                    "epay" or "waffo" or "waffo_pancake"=>raw,
                    "stripe"=>ReceiptAmount(item,"money"),
                    "creem"=>raw/reading.Scale,
                    _=>null
                };
                var currency=Text(item,"pay_currency")??Text(item,"currency");
                var unit=currency is "USD" or "CNY"?currency:null;
                var paid=unit==null?null:ReceiptAmount(item,"pay_amount")??
                    (channel=="epay"?ReceiptAmount(item,"money"):null);
                var bonus=ReceiptAmount(item,"bonus_amount")??0;
                var uncertain=amount==null || paid<0 || bonus<0 || bonus>amount ||
                    ReceiptAmount(item,"refund_amount") is >0 || Text(item,"refund_requested_at")!=null;
                if((amount??raw)>0)
                    list.Add(new("new:"+trade,time,amount??raw,uncertain?"订单渠道、退款或单位待核对":"New API 订单 · "+channel,
                        uncertain?0:bonus,uncertain?null:paid,uncertain || paid==null?null:unit,Review:uncertain));
            }
            Require(list.DistinctBy(d=>d.Reference).Count()==list.Count,"订单凭据重复");
            var state="已查个人充值订单";
            if(allowLogs && list.Count==0 && reading.Used!=null && new Uri(b.Address).Host is ("moyuu.cc" or "long.moyuu.cc"))
            {
                var logs=await RecentLog(b,from,reading.At,ct);
                list.AddRange(logs);
                if(logs.Length>0)state="已核对同期充值日志";
            }
            return new(b.User!,list.ToArray(),state);
        }
        Require(reading.AccountId>0,"缺少账户身份，未核对订单");
        string owner=reading.AccountId!.Value.ToString(CultureInfo.InvariantCulture);
        int unavailable=0;
        async Task<List<JsonElement>> Optional(string path)
        {
            try{return await Orders(b,path,true,ct,pages);}
            catch(HttpRequestException ex) when(!cancel.IsCancellationRequested && ex.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed)
            {unavailable++;return [];}
        }
        var orders=await Optional("/api/v1/payment/orders/my");
        var codes=await Optional("/api/v1/redeem/history");
        Require(unavailable<2,"无可用订单或兑换记录接口");
        var refunded=new List<(decimal Amount,long At)>();
        foreach(var item in orders)
        {
            if(Text(item,"order_type")!="balance" || Text(item,"completed_at")==null)continue;
            Require(item.GetProperty("user_id").GetRawText()==owner,"订单账户不符");
            long at=item.GetProperty("completed_at").GetDateTimeOffset().ToUnixTimeMilliseconds();
            var amount=RequiredAmount(item,"amount");
            if(amount<=0)continue;
            if(Text(item,"status")!="COMPLETED" || ReceiptAmount(item,"refund_amount") is >0 || Text(item,"refund_requested_at")!=null)
            {
                refunded.Add((amount,at));continue;
            }
            if(!InRange(at))continue;
            var bonus=ReceiptAmount(item,"bonus_amount")??0;
            var paid=ReceiptAmount(item,"pay_amount");
            var unit=Text(item,"currency");
            var review=bonus<0 || bonus>amount || paid<0;
            var noPayment=review || paid==null || unit is not ("USD" or "CNY");
            var number=Text(item,"order_no");
            var alias=number is {Length:>0 and <=96} && number.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
                ?"order-no:"+number:null;
            list.Add(new("order:"+item.GetProperty("id").GetRawText(),at,amount,
                noPayment && paid!=null?"sub2api 订单 · 实付币种未核实":"sub2api 订单",
                review?0:bonus,noPayment?null:paid,noPayment?null:unit,review,OrderNumber:alias));
        }
        foreach(var item in codes)
        {
            if(Text(item,"type")!="balance" || Text(item,"status")!="used")continue;
            Require(item.GetProperty("used_by").GetRawText()==owner,"订单账户不符");
            long at=item.GetProperty("used_at").GetDateTimeOffset().ToUnixTimeMilliseconds();
            decimal value=RequiredAmount(item,"value");
            if(value<=0 || !InRange(at) || refunded.Any(o=>o.Amount==value && Math.Abs(o.At-at)<=120000))continue;
            var key="redeem:"+item.GetProperty("id").GetRawText();
            var match=list.Where(d=>d.Reference.StartsWith("order:") && d.Amount==value && Math.Abs(d.At-at)<=120000).ToArray();
            // Public order DTOs omit the redemption code. Never store or forward code strings.
            if(match is [var one] && one.OtherReference==null)
                list[list.IndexOf(one)]=one with {OtherReference=key,Proof=one.Proof+" · 同期兑换"};
            else list.Add(new(key,at,value,"sub2api 兑换",Review:match.Length>0 || unavailable>0));
        }
        if(unavailable>0 && orders.Count==0)throw new InvalidDataException("未取得订单，兑换需核对");
        if(refunded.Any(o=>InRange(o.At)))throw new InvalidDataException("区间内存在退款或未完成订单");
        return new(owner,list.OrderBy(x=>x.At).ToArray(),unavailable==0?"已查订单和兑换记录":"部分明细接口不可用");
    }
}
