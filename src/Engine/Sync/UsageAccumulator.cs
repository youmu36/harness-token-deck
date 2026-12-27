namespace Deck;

internal sealed class UsageAccumulator
{
    internal long Tokens,Requests,Unknown,LiveUnknown;
    long read,covered,output,millis;
    internal bool Estimated;
    internal decimal? Rate=>covered==0?null:100m*read/covered;
    internal decimal? Tps=>millis==0?null:1000m*output/millis;
    internal readonly Dictionary<string,decimal> Cost=[],LiveCost=[];

    internal readonly HashSet<string> LiveDays=[],InterimDays=[];

    internal void Include(CloudDay day)
    {
        foreach(var row in day.Rows)
        {
            Add(row);
            if(row.History)continue;
            LiveDays.Add(day.Day);
            if(!day.Official)InterimDays.Add(day.Day);
        }
    }

    void Add(UsageNumbers row)
    {
        checked
        {
            Tokens+=row.Input+row.Output;
            Requests+=row.Requests;
            Unknown+=row.UnknownPrice;
            if(!row.History)LiveUnknown+=row.UnknownPrice;
            read+=row.Read;covered+=row.Covered;
            output+=row.TimedOutput+row.EstimatedOutput+row.UntimedOutput;
            millis+=row.TimedMilliseconds+row.EstimatedMilliseconds+row.OccupiedMinutes*60000;
            Estimated|=row.EstimatedMilliseconds>0 || row.OccupiedMinutes>0;
            foreach(var (unit,value) in row.Cost)
            {
                Cost[unit]=Cost.GetValueOrDefault(unit)+value;
                if(!row.History)LiveCost[unit]=LiveCost.GetValueOrDefault(unit)+value;
            }
        }
    }
}
