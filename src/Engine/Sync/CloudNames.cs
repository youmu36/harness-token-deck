using static Deck.SyncFormat;
using static Deck.Rules;
using System.Globalization;
using System.Text;

namespace Deck;

// Only actual transports opt in. The catalogue is for people, never a source of ledger records.
public interface ICloudIndex { }

internal static class CloudNames
{
    static string Label(string name)=>new(name.Where(c=>char.IsAsciiLetterOrDigit(c) ||
        c is >= '\u4e00' and <= '\u9fff').Take(16).ToArray());
    static string Type(string stream)=>stream switch
    {
        "open"=>"开账","credit"=>"充值","spend"=>"消费","balance"=>"余额",_=>"未知"
    };
    internal static string WalletPath(BookPacket p)
    {
        var first=p.Rows is {Length:>0}?p.Rows.Min(r=>r.At):p.Wallet.ObservedAt>0?p.Wallet.ObservedAt:p.Stamp;
        var last=p.Rows is {Length:>0}?p.Rows.Max(r=>r.At):first;
        var date=Day(first,p.Wallet.Offset);
        if(Day(last,p.Wallet.Offset)!=date)date+="_至_"+Day(last,p.Wallet.Offset);
        var type=Type(p.Stream!);
        if(p.Stream!="open" && p.Targets.Length>0)type+="校准";
        else if(p.Rows is {Length:>0} && p.Rows.All(r=>r.From!=null))type+="核对";
        return FormattableString.Invariant($"wallets-v6/{type}_{Label(p.Wallet.Alias)}_{date}_{p.Wallet.Unit}_PC-{p.Device[..8]}_v{p.Sequence:D6}_{p.Wallet.WalletId}_{p.Id}.json");
    }

    internal static bool Parse(string folder,string name,out string wallet,out string stream,out string id)
    {
        wallet=stream=id="";
        if(!name.EndsWith(".json",StringComparison.Ordinal))return false;
        if(folder==BookMerge.Folder)
        {
            if(name.Length!=70 || name[32]!='-')return false;
            wallet=name[..32];id=name[33..65];stream="legacy";
        }
        else
        {
            if(name.Length is <74 or >=200)return false;
            var parts=name[..^5].Split('_');
            if(parts.Length is not (8 or 10))return false;
            wallet=parts[^2];id=parts[^1];
            stream=parts[0] switch
            {
                "开账"=>"open","余额"=>"balance","充值" or "充值校准" or "充值核对"=>"credit",
                "消费" or "消费校准" or "消费核对"=>"spend",_=>""
            };
        }
        return stream!="" && ValidId(wallet) && ValidId(id);
    }

    internal static (string Path,byte[] Bytes) Index(SyncManifest m)
    {
        var day=DateTimeOffset.FromUnixTimeMilliseconds(m.GeneratedAt).ToString("yyyy-MM-dd_HHmmss",CultureInfo.InvariantCulture);
        var name=FormattableString.Invariant($"index/数据目录_{day}UTC_{Label(m.Alias)}_PC-{m.Device[..8]}_v{m.Sequence:D6}_{m.CommitId}.tsv");
        var text=new StringBuilder("\uFEFF类型\t账务月份\t来源\t版本\t相对路径\r\n");
        void Add(string type,string month,string path)=>text.Append(type).Append('\t').Append(month)
            .Append("\tPC-").Append(m.Device[..8]).Append('\t').Append(m.Sequence).Append('\t').Append(path).Append("\r\n");
        Add("同步清单","全部",SyncValidation.ManifestPath(m));
        foreach(var file in m.Files)
            Add(file.WalletId switch {"usage"=>"用量报表","unassigned"=>"未归属用量",_=>"旧版钱包日账"},file.Month,file.Path);
        if(m.Pricing is {} prices)
            for(int i=0;i<prices.Bytes.Length;i++)Add("计价设置","快照",PricingPart.PathFor(m.Device,m.Lineage,prices.Id,i));
        var bytes=Encoding.UTF8.GetBytes(text.ToString());
        Require(bytes.Length<=MaxPart);
        return(name,bytes);
    }
}
