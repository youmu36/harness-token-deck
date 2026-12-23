using System.Globalization;
using System.Text.Json;
using static Deck.Rules;

namespace Deck;

public record PriceChange(string Name,string Category,Quote? Before,Quote? After,string Status,string? Note)
{
    public string Company {get;init;}="";
    public bool Safe => Status is "新增" or "补价";
    public bool Selectable => Safe || Status=="更新";
}
public record PricePreview(string Id,string Provider,string Binding,PriceChange[] Rows,int Invalid);
public record ImportResult(int Added,int Filled,int Updated,int Skipped);

public sealed partial class Ledger
{
    public PricePreview PreviewPrices(Binding account,SiteCatalog catalog,CancellationToken cancel=default)
    {
        lock(gate)
        {
            Require(account.Id=="public" || LookupSite(account.Provider).Id==account.Id,"远程账户已更换，请重新读取");
            var old=StreamRows("SELECT name,category,quote FROM models",cancel).ToDictionary(r=>(string)r[0]!);
            var categories=Rows("SELECT name FROM categories").Select(r=>(string)r[0]!).ToHashSet();
            var changes=new List<PriceChange>();
            foreach(var model in catalog.Models)
            {
                cancel.ThrowIfCancellationRequested();
                var name=Name(model.Name);
                var row=old.GetValueOrDefault(name);
                string category=row?[1] as string ?? Group(name);
                if(!categories.Contains(category))category="待分组";
                var before=row?[2] is string data?Unpack<Quote>(data):null;
                if(model.Prices is not {Input:not null,Output:not null,Valid:true} prices)
                {
                    changes.Add(new(name,category,before,null,"跳过",model.Issue??"缺少有效报价"));
                    continue;
                }
                if(before is {Final:true} or {Currency:not "USD"} or {Unit:not 1000000})
                {
                    changes.Add(new(name,category,before,null,"跳过","保留本地最终价、币种或单位"));
                    continue;
                }
                // Missing remote fields must not erase a locally supplied cache price.
                var rates=prices with {Read=prices.Read??before?.Prices.Read,Write=prices.Write??before?.Prices.Write??0};
                var after=before==null ? new Quote("USD",1000000,rates) : before with {Prices=rates};
                bool missing=before==null || before is { Above:null,Peak:null,Prices:{Input:null,Output:null,Read:null,Write:null} };
                var status=row==null?"新增":missing?"补价":before!.Prices==rates?"相同":"更新";
                var notes=new List<string>();
                if(prices.Read==null)notes.Add(rates.Read==null?"命中价未知":"沿用命中价");
                if(prices.Write==null)notes.Add(before?.Prices.Write==null?"创建默认 0":"沿用创建价");
                if(before?.Peak!=null || before?.Above!=null)notes.Add("保留高级规则");
                changes.Add(new(name,category,before,after,status,string.Join(" · ",notes)));
            }
            var rows=changes.Select((c,i)=>c with {Company=catalog.Models[i].Company??Group(c.Name)})
                .GroupBy(c=>c.Company,StringComparer.OrdinalIgnoreCase)
                .SelectMany(group=>group.OrderBy(c=>c.Status=="跳过")).ToArray();
            return new(Id(),account.Provider,account.Id,rows,catalog.Invalid);
        }
    }
    public ImportResult ImportPrices(PricePreview preview,int[] selection,CancellationToken cancel=default)
    {
        var rows=preview.Rows;
        var chosen=selection;
        Require(chosen.Length>0 && chosen.Distinct().Count()==chosen.Length && chosen.All(i=>i>=0 && i<rows.Length && rows[i].Selectable),
            "请重新选择要导入的报价");
        int added=0,filled=0,updated=0;
        Write(()=>
        {
            Require(preview.Binding=="public" || LookupSite(preview.Provider).Id==preview.Binding,"远程账户已更换，请重新读取");
            foreach(var index in chosen)
            {
                cancel.ThrowIfCancellationRequested();
                var change=rows[index];
                var data=Rows("SELECT category,quote FROM models WHERE name=$0",change.Name).SingleOrDefault();
                Require((data==null)==(change.Status=="新增") && (data==null || data[0] as string==change.Category) &&
                    Pack(data?[1]==null?null:Unpack<Quote>(data[1]))==Pack(change.Before) &&
                    One("SELECT 1 FROM categories WHERE name=$0",change.Category)!=null,"模型池已变化，请重新读取原价");
                var quote=change.After!;
                quote.Validate();
                Require(!quote.Final && quote.Currency=="USD" && quote.Unit==1000000);
                Run("INSERT INTO models VALUES($0,$1,$2) ON CONFLICT(name) DO UPDATE SET quote=excluded.quote",
                    change.Name,change.Category,Pack(quote));
                if(change.Status=="新增")added++;
                else if(change.Status=="补价")filled++;
                else updated++;
            }
            cancel.ThrowIfCancellationRequested();
        });
        return new(added,filled,updated,rows.Length-chosen.Length+preview.Invalid);
    }
}
