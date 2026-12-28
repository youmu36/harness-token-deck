using static Deck.Rules;
using System.Globalization;

namespace Deck;

public sealed partial class Ledger
{
    public void Category(string? old, string? name, int? order = null) => Write(() =>
    {
        PricingChanged();
        Require(old != "待分组");
        if (old == null) Run("INSERT INTO categories VALUES($0,(SELECT count(*) FROM categories))", Name(name));
        else if (order != null)
        {
            var keys = Rows("SELECT name FROM categories ORDER BY position").Select(x => (string)x[0]!).ToList();
            Require(keys.Remove(old)); keys.Insert(Math.Clamp(order.Value, 1, keys.Count), old);
            for (int i = 0; i < keys.Count; i++) Run("UPDATE categories SET position=$0 WHERE name=$1", i, keys[i]);
        }
        else
        {
            if (name == null) Run("DELETE FROM categories WHERE name=$0", old);
            else Run("UPDATE categories SET name=$0 WHERE name=$1", Name(name), old);
            Run("UPDATE models SET category=$0 WHERE category=$1", name?.Trim() ?? "待分组", old);
        }
    });
    public void Model(string name, string category, Quote? quote) => Write(() =>
    {
        Require(One("SELECT 1 FROM categories WHERE name=$0", category) != null);
        quote?.Validate();
        PricingChanged();
        Run("INSERT INTO models VALUES($0,$1,$2) ON CONFLICT(name) DO UPDATE SET category=excluded.category,quote=excluded.quote", One("SELECT name FROM models WHERE name=$0",name) as string??ModelId(name), category, quote == null ? null : Pack(quote));
    });
    public ImportQuote[] BatchQuotes(string text,bool confirm,string? destination=null,bool legacyOrder=false)
    {
        var lines=text.Split('\n');
        Require(lines.Length<=500 && text.Length<=50000,"每次最多 500 行、5 万字符");
        List<ImportQuote> rows=[];
        var names=new HashSet<string>();
        lock(gate)
        {
            Require(destination==null || One("SELECT 1 FROM categories WHERE name=$0",destination)!=null,"目标分组已变更");
            for(int i=0;i<lines.Length;i++)
            {
                if(string.IsNullOrWhiteSpace(lines[i])) continue;
                var cells=lines[i].Split([',','\t'],StringSplitOptions.TrimEntries);
                try
                {
                    Require(cells.Length==7,"应有 7 列");
                    string name=ModelId(cells[0]);
                    Require(names.Add(name),"批次内名称重复");
                    decimal? PriceAt(int col)=>cells[col]==""?null:decimal.Parse(cells[col],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture);
                    var prices=legacyOrder ? new Rates(PriceAt(3),PriceAt(4),PriceAt(5),PriceAt(6))
                        : new Rates(PriceAt(3),PriceAt(5),PriceAt(6)??0,PriceAt(4));
                    var quote=new Quote(cells[1]=="RMB"?"CNY":cells[1],int.Parse(cells[2],CultureInfo.InvariantCulture),prices);
                    quote.Validate();
                    var category=destination ?? One("SELECT category FROM models WHERE name=$0",name) as string ?? Group(name);
                    if(One("SELECT 1 FROM categories WHERE name=$0",category)==null) category="待分组";
                    rows.Add(new(i+1,name,category,quote,null));
                }
                catch(Exception e) when(e is InvalidDataException or FormatException or OverflowException)
                {
                    rows.Add(new(i+1,cells[0],"",null,e is InvalidDataException?e.Message:"数值格式无效"));
                }
            }
            if(confirm)
            {
                Require(rows.Count>0 && rows.All(x=>x.Error==null),"请先修正所有报价");
                Write(()=>
                {
                    PricingChanged();
                    foreach(var row in rows) Run("INSERT INTO models VALUES($0,$1,$2) ON CONFLICT(name) DO UPDATE SET category=excluded.category,quote=excluded.quote",row.Name,row.Category,Pack(row.Quote));
                });
            }
        }
        return rows.ToArray();
    }
}
