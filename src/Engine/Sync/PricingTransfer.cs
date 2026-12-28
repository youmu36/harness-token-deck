using static Deck.Rules;
using static Deck.SyncFormat;

namespace Deck;

public sealed record PricingIndex(string Id,int[] Bytes,long UploadedAt);
public sealed record CloudModel(string Name,string Category,Quote? Quote);
public sealed record CloudGroup(string Name,decimal Factor,Dictionary<string,Quote> Quotes);
public sealed record CloudSupplier(string Name,string Currency,string? WalletId,CloudGroup[] Groups);
public sealed record CloudPricing(int Offset,string[] Categories,CloudModel[] Models,CloudSupplier[] Suppliers);

// Only this allowlist is serialized. No provider records, key references, endpoints or automatic factor bindings.
internal sealed record PriceLine(string Kind,string Name,string? Category=null,Quote? Price=null,decimal? Factor=null,
    string? Currency=null,string? WalletId=null);
internal sealed record PricingPart(string Space,string Device,string Lineage,string Id,int Page,int Offset,PriceLine[] Rows)
{
    internal static string PathFor(string device,string lineage,string id,int page)=>
        $"parts/{device}/{lineage}/pricing-{page:D3}-{id}.json";

    internal static CloudPricing Assemble(int offset,IEnumerable<PriceLine> rows)
    {
        Require(offset is >=-720 and <=840,"计价快照时区异常");
        var categories=new HashSet<string>();
        var models=new Dictionary<string,CloudModel>();
        var suppliers=new List<CloudSupplier>();
        var groups=new Dictionary<string,CloudGroup>();
        CloudGroup? current=null;
        void Finish()
        {
            if(suppliers.Count>0)suppliers[^1]=suppliers[^1] with {Groups=groups.Values.ToArray()};
            groups.Clear();current=null;
        }
        foreach(var line in rows)
        {
            if(line==null || Name(line.Name)!=line.Name)throw new InvalidDataException("计价快照名称无效");
            var name=line.Name;
            if(line.Price is {} quote)
            {
                Require(quote.Prices!=null && (quote.Additional==null || quote.Additional.All(step=>step?.Prices!=null)));
                quote.Validate();
            }
            switch(line.Kind)
            {
                case "category":Require(categories.Add(name));break;
                case "model":
                    Require(line.Category!=null && categories.Contains(line.Category) &&
                        models.TryAdd(name,new(name,line.Category,line.Price)),"云模型重复或缺少分类");
                    break;
                case "supplier":
                    Finish();
                    Require(line.WalletId==null || ValidId(line.WalletId));
                    suppliers.Add(new(name,Currency(line.Currency!),line.WalletId,[]));
                    break;
                case "group":
                    Require(suppliers.Count>0 && line.Factor is >=0 and <=10000,"云价格组或倍率无效");
                    current=new(name,line.Factor!.Value,[]);
                    Require(groups.TryAdd(name,current),"云端同一供应商有重复价格组");
                    break;
                case "price":
                    Require(current!=null && models.ContainsKey(name) && line.Price?.Currency==suppliers[^1].Currency &&
                        current.Quotes.TryAdd(name,line.Price!),"云价格组缺少模型、币种不符或报价重复");
                    break;
                default:throw new InvalidDataException("未知的云计价条目");
            }
        }
        Finish();
        Require(categories.Contains("待分组"),"计价快照缺少默认分类");
        return new(offset,categories.ToArray(),models.Values.ToArray(),suppliers.ToArray());
    }
}

public sealed partial class Ledger
{
    void PricingChanged()
    {
        if(syncSpace!=null && SyncOwner().Settings.Pricing)MarkSync("prices","state");
    }

    IEnumerable<PriceLine> PriceLines(SyncLink[] links,CancellationToken ct)
    {
        foreach(var row in Rows("SELECT name FROM categories ORDER BY position"))yield return new("category",(string)row[0]!);
        foreach(var row in StreamRows("SELECT name,category,quote FROM models ORDER BY rowid",ct))
            yield return new("model",(string)row[0]!, (string)row[1]!,row[2]==null?null:Unpack<Quote>(row[2]));
        foreach(var row in StreamRows("SELECT data FROM providers ORDER BY rowid",ct))
        {
            var supplier=Unpack<Provider>(row[0]);
            if(supplier.State!="active")continue;
            var groups=Groups(supplier.Id).Where(g=>g.State=="active").ToArray();
            if(groups.Length==0)continue;
            yield return new("supplier",supplier.Name,Currency:supplier.Currency,
                WalletId:links.SingleOrDefault(l=>l.Provider==supplier.Id)?.WalletId);
            foreach(var group in groups)
            {
                var edition=Version(LatestId(group.Id)!);
                yield return new("group",group.Name,Factor:edition.Factor);
                foreach(var (name,quote) in PoolQuotes(edition))yield return new("price",name,Price:quote);
            }
        }
    }

    PricingIndex FreezePrices(SyncIdentity owner,SyncLink[] links,string id,CancellationToken ct)
    {
        PriceLine[] rows;
        int offset;
        lock(gate)
        {
            RequireScope(owner);
            rows=PriceLines(links,ct).ToArray();
            offset=Settings.Offset;
        }
        _=PricingPart.Assemble(offset,rows);
        var sizes=new List<int>();
        void SavePage(PriceLine[] lines)
        {
            ct.ThrowIfCancellationRequested();
            var page=sizes.Count;
            Require(page<64,"计价快照超出 64 个分片");
            byte[] bytes;
            try{bytes=Encode(new PricingPart(owner.Space,owner.Device,owner.Lineage,id,page,offset,lines));}
            catch(InvalidDataException) when(lines.Length>1)
            {
                SavePage(lines[..(lines.Length/2)]);
                SavePage(lines[(lines.Length/2)..]);
                return;
            }
            var path=PricingPart.PathFor(owner.Device,owner.Lineage,id,page);
            Write(()=>
            {
                RequireScope(owner);
                Run("INSERT OR REPLACE INTO sync_part VALUES($0,$1,$2)",owner.Space,path,bytes);
            });
            sizes.Add(bytes.Length);
        }
        foreach(var chunk in rows.Chunk(1500))SavePage(chunk);
        return new(id,sizes.ToArray(),Now);
    }

    static string PricingKey(SyncManifest m)=>$"sync:prices:{m.Space}:{m.Device}:{m.Lineage}";
}
