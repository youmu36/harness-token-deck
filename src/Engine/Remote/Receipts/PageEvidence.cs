using System.Globalization;
using System.Text.RegularExpressions;
using static Deck.Rules;

namespace Deck;

public sealed record ReceiptRow(string Source,string? Reference,long At,decimal? Amount,decimal? Paid,string? Unit,
    string Kind,bool Review=false,decimal Gift=0,string? Order=null,string? Issue=null,bool CurrencyShown=false,bool NeedsCurrency=false);
public sealed record ReceiptPage(string Kind,int Number,int? Total,bool More,ReceiptRow[] Rows,bool FilterVerified=true,int? PageCount=null);
public sealed record ReceiptRange(ReceiptRow[] Rows,bool Complete,string? Issue,int Pages,long? From=null,long? Through=null);
public sealed record ReceiptPairing(ReceiptRow[] Activity,ReceiptRow[] UnmatchedOrders);
public sealed record PageLine(string Time,string Type,string Details,string? Reference=null,string? Paid=null,string? State=null);

public static partial class PageEvidence
{
    [GeneratedRegex(@"^(?:使用在线充值成功|Online top-up successful)\s*[,，]\s*(?:充值金额|Top-up amount)\s*[:：]\s*[$＄]([0-9]{1,16}(?:\.[0-9]{1,12})?)\s*(?:额度|credits)\s*[,，]\s*(?:支付金额|Paid)\s*[:：]\s*([0-9]{1,16}(?:\.[0-9]{1,12})?)$",RegexOptions.CultureInvariant,100)]
    private static partial Regex Topup();
    [GeneratedRegex(@"^\+?\s*([¥￥$＄]?)\s*([0-9]{1,16}(?:\.[0-9]{1,12})?)$",RegexOptions.CultureInvariant,100)]
    private static partial Regex Value();
    static decimal Number(string input)=>decimal.Parse(input,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture);
    public static ReceiptRow Log(long at,string type,string details,string? unit)
    {
        if(type is "退款" or "充值退款")return new("log",null,at,null,null,null,"refund",true,Issue:"退款需单独核对");
        if(type is not ("充值" or "Top-up" or "Recharge") || details.Length>400)return new("log",null,at,null,null,null,"unknown",true,Issue:"充值类型或格式不符");
        var match=Topup().Match(details.Trim());
        if(!match.Success)return new("log",null,at,null,null,null,"unknown",true,Issue:"详情未同时列明到账和实付");
        var amount=Number(match.Groups[1].Value);
        var paid=Number(match.Groups[2].Value);
        return new("log",null,at,amount,paid,unit==null?null:Currency(unit),"credit",unit==null || amount<=0,
            Issue:unit==null?"请确认实付币种":null,NeedsCurrency:unit==null && amount>0);
    }
    public static ReceiptRow Parse(PageLine line,string kind,int offset,string? unit)
    {
        Require(offset is >=-720 and <=840 && line.Time.Length<=30 && line.Details.Length<=500,"网页记录格式异常");
        Require(DateTime.TryParseExact(line.Time.Trim().Replace('T',' '),["yyyy-M-d HH:mm:ss","yyyy/M/d HH:mm:ss","yyyy-M-d HH:mm","yyyy/M/d HH:mm"],
            CultureInfo.InvariantCulture,DateTimeStyles.None,out var date),"无法核对记录时间");
        var at=new DateTimeOffset(date,TimeSpan.FromMinutes(offset)).ToUnixTimeMilliseconds();
        if(kind=="log")return Log(at,line.Type,line.Details,unit);
        if(kind=="activity")
        {
            var value=Value().Match(line.Details.Trim());
            if(!line.Type.StartsWith("余额充值",StringComparison.Ordinal) || !line.Details.TrimStart().StartsWith('+') ||
                !value.Success || value.Groups[1].Value is not ("$" or "＄") || Number(value.Groups[2].Value)<=0)
                return new(kind,null,at,null,null,null,"unknown",true,Issue:"不是正数美元到账");
            return new(kind,null,at,Number(value.Groups[2].Value),null,null,"unmatched",true,Issue:"待核对到账性质");
        }
        if(kind=="wallet")return WalletOrder(line,at);
        Require(kind=="order");
        if(line.State is "已退款" or "退款中")return new(kind,null,at,null,null,null,"refund",true);
        if(line.State!="已完成" || line.Type.Contains("订阅",StringComparison.Ordinal))
            return new(kind,null,at,null,null,null,"excluded");
        var paid=Value().Match(line.Paid?.Trim()??"");
        if(!paid.Success || line.Reference is not {Length:>0 and <=96} ||
            line.Reference.Any(c=>!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            return new(kind,null,at,null,null,null,"unknown",true,Issue:"订单缺少实付或编号");
        var currency=paid.Groups[1].Value switch {"¥" or "￥"=>"CNY","$" or "＄"=>"USD",_=>unit};
        return new(kind,line.Reference,at,null,Number(paid.Groups[2].Value),currency,"order",
            currency==null || unit!=null && currency!=unit,
            Issue:currency==null?"请确认币种":unit!=null && currency!=unit?"订单币种与预选不同，请单独核对":null,
            CurrencyShown:paid.Groups[1].Length>0);
    }

    static ReceiptRow WalletOrder(PageLine line,long at)
    {
        var reference=line.Reference;
        if(reference is not {Length:>0 and <=96} || reference.Any(c=>!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            return new("wallet",null,at,null,null,null,"unknown",true,Issue:"缺少有效订单编号");
        var state=line.State?.ToLowerInvariant();
        if(state is "pending" or "待支付" or "失败" or "取消" or "failed" or "cancelled" || line.Type=="订阅")
            return new("wallet",reference,at,null,null,null,"excluded");
        if(state is not ("success" or "成功"))return new("wallet",reference,at,null,null,null,"refund",true,Issue:"退款或状态待核对");
        var amount=Value().Match(line.Details.Trim());
        var raw=(line.Paid??"").Trim().ToUpperInvariant();
        var paid=Value().Match(raw.Replace("CNY","").Replace("USD","").Trim());
        var cny=raw.Contains("CNY") || raw.Contains('¥') || raw.Contains('￥');
        var usd=raw.Contains("USD") || raw.Contains('$') || raw.Contains('＄');
        if(!amount.Success || amount.Groups[1].Value is not ("$" or "＄") || Number(amount.Groups[2].Value)<=0 ||
            !paid.Success || cny==usd)
            return new("wallet",reference,at,null,null,null,"unknown",true,Issue:"未核实额度或实付币种");
        return new("wallet",reference,at,Number(amount.Groups[2].Value),Number(paid.Groups[2].Value),
            cny?"CNY":"USD","credit",CurrencyShown:true);
    }

    public static string ValidateUrl(Binding binding,string? address)
    {
        var path=binding.Kind=="New API"?"/usage-logs/common":"/orders";
        if(string.IsNullOrWhiteSpace(address))return binding.Address+path;
        Require(address.Length<=1800 && Uri.TryCreate(address,UriKind.Absolute,out _),"请填写 HTTPS 记录页网址");
        var site=new Uri(address).GetLeftPart(UriPartial.Authority);
        Require(SubKeys.SameOrigin(binding.Address,address) || binding.Kind=="New API" &&
            binding.Address is "https://moyuu.cc" or "https://long.moyuu.cc" &&
            site is "https://moyuu.cc" or "https://long.moyuu.cc" && SubKeys.SameOrigin(site,address),
            "记录页必须是已核对的 HTTPS 站点");
        return address;
    }
}
