namespace Deck;

internal enum MoneyRole { Legacy,LocalDebit,LocalMissing,EstimateOnly,History }

internal record Fact(string Source, Usage U, string Day, int Offset, long? Branch, string? Provider = null, string? Version = null,
    decimal? Amount = null, string? Currency = null, bool Settled = false, int Revision = 0, decimal[]? Parts = null,bool Classified=false,
    string? Period=null,MoneyRole Role=MoneyRole.Legacy);
