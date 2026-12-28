using System.Collections.Immutable;
using System.Globalization;

namespace Deck;

// One revision replaces the whole day, including dimensions that disappeared.
// A future transport must scope revisions to a particular device and ledger lineage.
public sealed record DailyStatistics(string Day, long Revision, long Through, bool Official,
    ImmutableArray<UsageNumbers> Rows);

public sealed record UsageNumbers(string Source, string Model, bool History,
    long Requests, long Input, long Output, long Read, long Covered, long CacheSamples,
    long Written, long WriteSamples, long Compact, long Classified, long Breaks, long LargeMisses,
    long UnknownPrice, ImmutableSortedDictionary<string,decimal> Cost,
    long TimedOutput, long TimedMilliseconds, long EstimatedOutput, long EstimatedMilliseconds,
    long UntimedOutput, long OccupiedMinutes)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DayBreakdown? Report {get;init;}
    internal static UsageNumbers From(string source,string model,bool history,Totals t)
    {
        var s=t.Speed ?? Speed.Legacy(t);
        return new(source,model,history,t.Count,t.Input,t.Output,t.Read,t.Covered,t.CacheSamples,
            t.Written,t.WriteSamples,t.Compact,t.Classified,t.Breaks,t.LargeMisses,t.Unknown,
            t.Cost.ToImmutableSortedDictionary(StringComparer.Ordinal),s.Output,s.Millis,
            s.ApproxOutput,s.ApproxMillis,s.Untimed,s.Minutes);
    }
}

public sealed partial class Ledger
{
    // Materialize under the same lock as publication. Never read facts or expose mutable ledger objects.
    public DailyStatistics? StatisticsFor(DateOnly date, CancellationToken cancel=default)
    {
        var day=date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        lock(gate)
        {
            cancel.ThrowIfCancellationRequested();
            var progress=Rows("SELECT revision,through,official FROM progress WHERE day=$0",day).SingleOrDefault();
            if(progress==null)return null;
            var rows=StreamRows("""
                SELECT source,model,history,data FROM published WHERE day=$0 AND hour=-1
                ORDER BY source,model,history
                """,cancel,day);
            return new(day,(long)progress[0]!, (long)progress[1]!, (long)progress[2]! == 1, DailyRows.Project(rows));
        }
    }
}

internal static class DailyRows
{
    internal static ImmutableArray<UsageNumbers> Project(IEnumerable<object?[]> rows)
    {
        var result=ImmutableArray.CreateBuilder<UsageNumbers>();
        (string Source,string Model,bool History) previous=default;
        Totals? totals=null;
        void Flush()
        {
            if(totals!=null)result.Add(UsageNumbers.From(previous.Source!,previous.Model!,previous.History,totals));
        }
        foreach(var row in rows)
        {
            var key=((string)row[0]!, (string)row[1]!, (long)row[2]! == 1);
            if(key!=previous)
            {
                Flush();
                previous=key;
                totals=new();
            }
            totals!.Merge(Ledger.Unpack<Totals>(row[3]));
        }
        Flush();
        return result.ToImmutable();
    }
}
