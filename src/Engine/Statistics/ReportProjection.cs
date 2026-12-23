using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    // Keep the persisted contract intact. These read-only projections skip nested price subsets
    // and per-minute slots while deserializing, before building report totals.
    static readonly System.Text.Json.JsonSerializerOptions ReportJson=ReportOptions();
    static System.Text.Json.JsonSerializerOptions ReportOptions()
    {
        var resolver=new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info=>{
            if(info.Type==typeof(Totals) || info.Type==typeof(Speed))
                foreach(var property in info.Properties.Where(p=>p.Name is "priced" or "slots").ToArray())
                    info.Properties.Remove(property);
        });
        return new(System.Text.Json.JsonSerializerDefaults.Web){TypeInfoResolver=resolver};
    }
    static Totals ReportRow(object? value)=>System.Text.Json.JsonSerializer.Deserialize<Totals>((string)value!,ReportJson)!;
    static Totals Bucket(Dictionary<string, Totals> map, string key) => map.TryGetValue(key, out var b) ? b : map[key] = new();
    static Totals Single(Fact f)
    {
        var t = new Totals { Components = f.Parts ?? new decimal[4] }; t.Add(f.U.Tokens, f.U.Duration, f.Currency, f.Amount, f.U.Compact); return t;
    }
}
