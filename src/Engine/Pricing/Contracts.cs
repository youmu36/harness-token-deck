using static Deck.Rules;
using System.Globalization;

namespace Deck;

public record GroupDraft(string Group,decimal Factor);
public record ImportQuote(int Line,string Name,string Category,Quote? Quote,string? Error);
public record Provider(string Id, string Name, string Currency, string State="active", string? Website=null, string? Api=null);
public record Edition(string Id, string Provider, string Group, int Number, long At, decimal Factor, Dictionary<string, Quote> Quotes, string GroupId="",string? ProviderName=null);
