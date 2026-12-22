using System.Text.Json;
using System.Globalization;
using static Deck.Rules;
namespace Deck;

public record Deposit(string Reference,long At,decimal Amount,string Proof,decimal Bonus=0,decimal? Paid=null,
    string? Unit=null,bool Review=false,string? OtherReference=null);
public record ReceiptBatch(string Account,Deposit[] Items,string State);

public sealed partial class RemoteClient
{
    static string? Text(JsonElement row,string name)=>row.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
    static decimal? Money(JsonElement row,string key)=>row.TryGetProperty(key,out var field)&&field.ValueKind==JsonValueKind.Number&&field.TryGetDecimal(out var n)?n:null;

    // A truncated page, wrong owner or inconsistent response is never a complete batch.
    async Task<List<JsonElement>> Orders(Binding b,string path,bool sub,CancellationToken cancel)
    {
        var result=new List<JsonElement>();
        HashSet<long> ids=[];
        int? total=null;
        for(int page=1;page<=10;page++)
        {
            var raw=await Read(b,path+(sub?"?page=":"?p=")+page+"&page_size=100",true,cancel);
            var data=sub?SubData(raw):Data(raw);
            bool legacy=data.ValueKind==JsonValueKind.Array;
            var items=legacy?data:data.GetProperty("items");
            var size=legacy?items.GetArrayLength():data.GetProperty("total").GetInt32();
            Require(total==null || total==size);
            total=size;
            if(!legacy && data.TryGetProperty("page",out var n))Require(n.GetInt32()==page);
            foreach(var row in items.EnumerateArray())
            {
                var id=row.GetProperty("id").GetInt64();
                Require(id>0 && ids.Add(id));
                result.Add(row);
            }
            if(result.Count==total)return result;
            Require(items.GetArrayLength()>0 && result.Count<total);
        }
        throw new InvalidDataException("订单分页不完整");
    }

    internal async Task<(int Rows,int WithQuota)> TopupLogCoverage(Binding account,long from,long until,CancellationToken cancel)
    {
        Require(account.Kind=="New API" && account.User!=null);
        using var timeout=TimeoutFor(cancel);
        var data=Data(await Read(account,$"/api/log/self?type=1&p=1&page_size=100&start_timestamp={from/1000}&end_timestamp={until/1000}",true,timeout.Token));
        var items=data.GetProperty("items").EnumerateArray().Where(row=>
            Money(row,"type")==1 && Money(row,"created_at") is decimal seconds && seconds*1000>from && seconds*1000<=until).ToArray();
        return (items.Length,items.Count(row=>Money(row,"quota")>0));
    }

    public async Task<ReceiptBatch> Deposits(Binding b,Reading reading,long from,CancellationToken cancel)
    {
        Require(b.Currency=="USD" && b.Kind is "New API" or "sub2api 账户");
        using var timeout=TimeoutFor(cancel);
        var ct=timeout.Token;
        var list=new List<Deposit>();
        bool InRange(long at)=>at>from && at<=reading.At;
        if(b.Kind=="New API")
        {
            Require(reading.Scale>0 && b.User!=null);
            foreach(var item in await Orders(b,"/api/user/topup/self",false,ct))
            {
                if(Text(item,"status")!="success")continue;
                Require(item.GetProperty("user_id").GetRawText()==b.User);
                var time=checked(item.GetProperty("complete_time").GetInt64()*1000);
                if(!InRange(time))continue;
                var raw=Money(item,"amount");
                // The subscription mirror has amount=0 even for Stripe.
                if(raw==0 || Text(item,"order_type")=="subscription")continue;
                var channel=Text(item,"payment_provider");
                var trade=Name(Text(item,"trade_no"));
                var amount=channel switch
                {
                    "epay" or "waffo" or "waffo_pancake"=>raw,
                    "stripe"=>Money(item,"money"),
                    "creem"=>raw/reading.Scale,
                    _=>null
                };
                var uncertain=amount==null || Text(item,"currency") is string unit && unit is not ("USD" or "CNY");
                if((amount??raw)>0)
                    list.Add(new("new:"+trade,time,(amount??raw)!.Value,uncertain?"订单渠道或单位待核对":"New API 订单 · "+channel,Review:uncertain));
            }
            Require(list.DistinctBy(d=>d.Reference).Count()==list.Count);
            var state="已查个人充值订单";
            // Log ids may be renumbered as the list changes. Never use logs as posting keys.
            if(list.Count==0)
            {
                try
                {
                    var logs=await TopupLogCoverage(b,from,reading.At,ct);
                    if(logs.Rows>0)state+="，有同期充值日志，仅作参考";
                }
                catch(Exception) when(!cancel.IsCancellationRequested){state+="，辅助日志不可用";}
            }
            return new(b.User!,list.ToArray(),state);
        }
        Require(reading.AccountId>0,"缺少账户身份，未核对订单");
        string owner=reading.AccountId!.Value.ToString(CultureInfo.InvariantCulture);
        int unavailable=0;
        async Task<List<JsonElement>> Optional(string path)
        {
            try{return await Orders(b,path,true,ct);}
            catch(Exception ex) when(!cancel.IsCancellationRequested && ex is HttpRequestException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException)
            {unavailable++;return [];}
        }
        var orders=await Optional("/api/v1/payment/orders/my");
        var codes=await Optional("/api/v1/redeem/history");
        Require(unavailable<2,"无可用订单或兑换记录接口");
        var refunded=new List<(decimal Amount,long At)>();
        foreach(var item in orders)
        {
            if(Text(item,"order_type")!="balance" || Text(item,"completed_at")==null)continue;
            Require(item.GetProperty("user_id").GetRawText()==owner);
            long at=item.GetProperty("completed_at").GetDateTimeOffset().ToUnixTimeMilliseconds();
            var amount=item.GetProperty("amount").GetDecimal();
            if(amount<=0)continue;
            if(Text(item,"status")!="COMPLETED" || Money(item,"refund_amount") is >0 || Text(item,"refund_requested_at")!=null)
            {
                refunded.Add((amount,at));continue;
            }
            if(!InRange(at))continue;
            var bonus=Money(item,"bonus_amount")??0;
            var paid=Money(item,"pay_amount");
            var unit=Text(item,"currency");
            var review=bonus<0 || bonus>amount || paid<0 || (paid!=null || unit!=null) && unit is not ("USD" or "CNY");
            list.Add(new("order:"+item.GetProperty("id").GetRawText(),at,amount,"sub2api 订单",
                review?0:bonus,review?null:paid,review?null:unit,review));
        }
        foreach(var item in codes)
        {
            if(Text(item,"type")!="balance" || Text(item,"status")!="used")continue;
            Require(item.GetProperty("used_by").GetRawText()==owner);
            long at=item.GetProperty("used_at").GetDateTimeOffset().ToUnixTimeMilliseconds();
            decimal value=item.GetProperty("value").GetDecimal();
            if(value<=0 || !InRange(at) || refunded.Any(o=>o.Amount==value && Math.Abs(o.At-at)<=120000))continue;
            var key="redeem:"+item.GetProperty("id").GetRawText();
            var match=list.Where(d=>d.Reference.StartsWith("order:") && d.Amount==value && Math.Abs(d.At-at)<=120000).ToArray();
            // Public order DTOs omit the redemption code. Never store or forward code strings.
            if(match is [var one] && one.OtherReference==null)
                list[list.IndexOf(one)]=one with {OtherReference=key,Proof="订单与兑换同额同期"};
            else list.Add(new(key,at,value,"sub2api 兑换",Review:match.Length>0 || unavailable>0));
        }
        return new(owner,list.OrderBy(x=>x.At).ToArray(),unavailable==0?"已查订单和兑换记录":"部分明细接口不可用");
    }
}
