using static Deck.Rules;
namespace Deck;

internal static class UsageContribution
{
    internal static void Apply(Totals b, Fact f, int sign)
    {
        if(b.Speed==null && b.Count>0)
            b.Speed=Speed.Legacy(b);
        (b.Speed??=new()).Add(f.U.Tokens.Output,f.U.Duration,f.U.Started,f.U.At,sign,f.U.EstimateMs,f.U.OutputEnd);
        if(f.Classified)b.Classify(f.U.Tokens,f.U.Compact,sign);
        b.Add(f.U.Tokens, f.U.Duration, f.Currency, f.Amount, f.U.Compact, sign);
        if (f.Amount != null)
            (b.Priced ??= new()).Add(f.U.Tokens, f.U.Duration, f.Currency, f.Amount, f.U.Compact, sign);
        if (f.Parts != null && f.Amount != null) for (int i = 0; i < 4; i++) b.Components[i] += sign * f.Parts[i];
    }
}
