using static Deck.Rules;

namespace Deck;

public sealed record PricingSource(string Device,string Lineage,string Alias,long UploadedAt,string Id);
public sealed record PricingPreview(string Id,CloudPricing Prices,string?[] Targets,string[] Existing);
public sealed record SupplierSelection(int Index,string? Provider,string[] Groups);
public sealed record PricingSelection(string Id,string[] Models,SupplierSelection[] Suppliers,bool Replace);

public sealed partial class Ledger
{
    sealed record PricingDraft(PricingSource Source,string Space,long Scope,long Until,string Local,string Id);
    PricingDraft? priceDraft;

    public PricingSource[] PricingSources()
    {
        lock(gate)
        {
            if(Identity is not {} owner)return [];
            return Rows("""
                SELECT manifest FROM sync_heads WHERE space=$0 AND device<>$1 AND json_extract(manifest,'$.pricing.id') IS NOT NULL
                ORDER BY json_extract(manifest,'$.pricing.uploadedAt') DESC
                """,owner.Space,owner.Device).Select(r=>Unpack<SyncManifest>(r[0]))
                .Select(m=>new PricingSource(m.Device,m.Lineage,m.Alias,m.Pricing!.UploadedAt,m.Pricing.Id)).ToArray();
        }
    }

    CloudPricing ReadPricing(PricingSource source)
    {
        var owner=SyncOwner();
        var head=LastHead(owner,source.Device,source.Lineage);
        Require(source.Device!=owner.Device && head?.Pricing!=null && head.Pricing.Id==source.Id,
            "来源设备的计价设置已更新，请重新预览");
        return Config<CloudPricing>(PricingKey(head!));
    }

    Provider[] PricingTargets()=>Rows("SELECT data FROM providers ORDER BY rowid")
        .Select(r=>Unpack<Provider>(r[0])).Where(p=>p.State=="active").ToArray();

    string LocalPricingState()=>Pack(new {Settings.Offset,Providers=PricingTargets().Select(p=>new {p.Id,p.Name,p.Currency}),
        Lines=PriceLines(SyncLinks(),default)});

    public PricingPreview PreviewPricing(PricingSource source)
    {
        lock(gate)
        {
            var owner=SyncOwner();
            var prices=ReadPricing(source);
            var providers=PricingTargets();
            var links=SyncLinks();
            string? Target(CloudSupplier supplier)
            {
                var linked=links.FirstOrDefault(l=>l.WalletId==supplier.WalletId);
                if(linked!=null && linked.Unit==supplier.Currency)return linked.Provider;
                var names=providers.Where(p=>p.Name==supplier.Name && p.Currency==supplier.Currency).ToArray();
                return names.Length==1?names[0].Id:null;
            }
            var id=Id();
            priceDraft=new(source,owner.Space,owner.Scope,Now+300000,LocalPricingState(),id);
            return new(id,prices,prices.Suppliers.Select(Target).ToArray(),
                Rows("SELECT name FROM models WHERE quote IS NOT NULL").Select(r=>(string)r[0]!).ToArray());
        }
    }

    public void ImportPricing(PricingSelection selection)
    {
        Write(()=>
        {
            var owner=SyncOwner();
            var draft=priceDraft;
            Require(draft!=null && draft.Id==selection.Id && draft.Until>Now && draft.Space==owner.Space &&
                draft.Scope==owner.Scope && LocalPricingState()==draft.Local,"本机设置已变化或预览已过期，请重新预览");
            var prices=ReadPricing(draft!.Source);
            var models=prices.Models.ToDictionary(m=>m.Name);
            var selected=selection.Models.ToHashSet();
            Require(selected.Count==selection.Models.Length && selected.All(models.ContainsKey) &&
                selection.Suppliers.DistinctBy(s=>s.Index).Count()==selection.Suppliers.Length &&
                (selected.Count>0 || selection.Suppliers.Length>0),"请选择要导入的模型或价格组");
            void CheckZone(Quote? quote)=>Require(quote?.Scheduled!=true || prices.Offset==Settings.Offset,
                "分时价格的账务时区与本机不同，请先核对时区");
            foreach(var category in prices.Categories)
                Run("INSERT OR IGNORE INTO categories VALUES($0,(SELECT count(*) FROM categories))",category);
            foreach(var model in prices.Models.Where(m=>selected.Contains(m.Name)))
            {
                CheckZone(model.Quote);
                // Never erase a known price with an unpriced discovery.
                Run("""
                    INSERT INTO models VALUES($0,$1,$2) ON CONFLICT(name) DO UPDATE SET
                        category=excluded.category,quote=coalesce(excluded.quote,models.quote)
                    WHERE $3 OR models.quote IS NULL
                    """,model.Name,model.Category,model.Quote==null?null:Pack(model.Quote),selection.Replace);
            }
            var used=new HashSet<string>();
            foreach(var item in selection.Suppliers)
            {
                Require(item.Index>=0 && item.Index<prices.Suppliers.Length && item.Groups.Length>0);
                var supplier=prices.Suppliers[item.Index];
                var provider=item.Provider;
                if(provider==null)
                {
                    Require(!PricingTargets().Any(p=>p.Name==supplier.Name && p.Currency==supplier.Currency),
                        "已有同名供应商，请选择对应的本机供应商");
                    provider=Id();
                    CreateCore(new(provider,supplier.Name,supplier.Currency),0,0,0);
                }
                var local=ActiveProvider(provider);
                Require(local.Currency==supplier.Currency && used.Add(provider),"目标供应商重复或币种不符");
                var existing=Groups(provider).Where(g=>g.State=="active").ToDictionary(g=>g.Name);
                var groups=supplier.Groups.Where(g=>item.Groups.Contains(g.Name)).ToArray();
                Require(groups.Length==item.Groups.Length,"请重新选择价格组");
                foreach(var group in groups)
                {
                    var old=existing.GetValueOrDefault(group.Name);
                    if(old!=null && !selection.Replace)continue;
                    foreach(var (name,quote) in group.Quotes)
                    {
                        CheckZone(quote);
                        Run("INSERT OR IGNORE INTO models VALUES($0,$1,NULL)",name,models[name].Category);
                    }
                    PublishCore(provider,group.Name,group.Factor,group.Quotes.Keys.ToArray(),old?.Id,group.Quotes,null);
                }
            }
            PricingChanged();
            priceDraft=null;
        });
        lock(gate)CatalogRevision++;
    }
}
