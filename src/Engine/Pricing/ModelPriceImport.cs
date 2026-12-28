using System.Globalization;
using System.Text.Json;
using static Deck.Rules;

namespace Deck;

public record PriceChange(string Name,string Category,Quote? Before,Quote? After,string Status,string? Note)
{
    public string Company {get;init;}="";
    public string? Channel {get;init;}
    public bool ChooseChannel {get;init;}
    public bool Review {get;init;}
    public bool Safe => !Review && !ChooseChannel && (Status is "新增" or "补价");
    public bool Selectable => Status is "新增" or "补价" or "更新";
}
public record PricePreview(string Id,string Provider,string Binding,PriceChange[] Rows,int Invalid,int Offset);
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
            var choices=catalog.Models.GroupBy(m=>m.Name).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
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
                var remote=model.Quote!;
                var advanced=remote.Above!=null || remote.Scheduled;
                var after=(advanced?remote:before??remote) with {Prices=rates};
                if(advanced)
                {
                    Rates? Fill(Rates? r)=>r==null?null:r with {Write=r.Write??0};
                    after=after with {Peak=Fill(remote.Peak),Above=Fill(remote.Above),
                        Additional=remote.Additional?.Select(step=>step with {Prices=Fill(step.Prices)!}).ToArray()};
                }
                bool missing=before==null || before is { Above:null,Scheduled:false,Prices:{Input:null,Output:null,Read:null,Write:null} };
                var status=row==null?"新增":missing?"补价":before!.SameAs(after)?"相同":"更新";
                var notes=new List<string>();
                if(prices.Read==null)notes.Add(rates.Read==null?"命中价未知":"沿用命中价");
                if(prices.Write==null)notes.Add(before?.Prices.Write==null?"创建默认 0":"沿用创建价");
                if(model.Issue!=null)notes.Add(model.Issue);
                if(before?.Scheduled==true || before?.Above!=null)
                    notes.Add(!advanced?"保留本地规则":status=="更新"?"用站点规则替换本地规则":"规则相同");
                if(advanced && (after.Above is {Read:null} || after.Peak is {Read:null} || after.Additional?.Any(s=>s.Prices.Read==null)==true))
                    notes.Add("部分命中价未知，组内需补齐");
                changes.Add(new(name,category,before,after,status,string.Join(" · ",notes)));
            }
            var rows=changes.Select((c,i)=>c with {Company=catalog.Models[i].Company??Group(c.Name),Channel=catalog.Models[i].Channel,ChooseChannel=choices.Contains(c.Name),Review=catalog.Models[i].Review})
                .GroupBy(c=>c.Company,StringComparer.OrdinalIgnoreCase)
                .SelectMany(group=>group.OrderBy(c=>c.Status=="跳过")).ToArray();
            return new(Id(),account.Provider,account.Id,rows,catalog.Invalid,Settings.Offset);
        }
    }
    public ImportResult ImportPrices(PricePreview preview,int[] selection,CancellationToken cancel=default)
    {
        var rows=preview.Rows;
        var chosen=selection;
        Require(chosen.Length>0 && chosen.Distinct().Count()==chosen.Length && chosen.All(i=>i>=0 && i<rows.Length && rows[i].Selectable),
            "请重新选择要导入的报价");
        Require(chosen.DistinctBy(i=>rows[i].Name).Count()==chosen.Length,"同名模型只能选择一个渠道的报价");
        int added=0,filled=0,updated=0;
        Write(()=>
        {
            PricingChanged();
            Require(preview.Offset==Settings.Offset || !chosen.Any(i=>rows[i].After!.Scheduled),"账务时区已改变，请重新预览分时价格");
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
