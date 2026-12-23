using static Deck.Rules;
using System.Globalization;

namespace Deck;

internal static class FactPricing
{
    // Build the legacy spelling index once per edition. Conflicting keys remain unpriced.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Edition,Dictionary<string,Quote?>> spelling=new();
    internal static Quote? QuoteFor(Edition v,string model)
    {
        var quote=v.Quotes.GetValueOrDefault(model);
        if(quote==null)
        {
            var index=spelling.GetValue(v,edition=>
            {
                var names=new Dictionary<string,Quote?>();
                foreach(var (key,value) in edition.Quotes)
                {
                    var normalized=ModelId(key);
                    if(!names.TryAdd(normalized,value))names[normalized]=null;
                }
                return names;
            });
            quote=index.GetValueOrDefault(ModelId(model));
        }
        return quote;
    }
    internal static Fact Price(Fact fact,Edition v,string currency)
    {
        var when = Local(fact.U.At, fact.Offset);
        var quote=QuoteFor(v,fact.U.Model);
        var parts = quote?.Breakdown(fact.U.Tokens, v.Factor, when.Hour * 60 + when.Minute,
            weekday: when.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)when.DayOfWeek);
        return fact with { Version = v.Id, Provider = v.Provider, Amount = parts?.Sum(), Parts = parts, Currency = currency };
    }
}
