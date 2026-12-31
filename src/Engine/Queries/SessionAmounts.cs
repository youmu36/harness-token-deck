namespace Deck;

public record BranchSlice(long Count,long Tokens,long Unknown,string? Unit,decimal Amount,long First,long Last,SessionTiming? Timing=null)
{
    public BranchSlice Add(BranchSlice b)
    {
        // A prior version did not store hit counts and timing. Do not report partial averages as complete.
        var timing=Timing!=null && b.Timing!=null?Timing:null;
        if(timing!=null)timing.Merge(b.Timing!);
        return new(Count+b.Count,Tokens+b.Tokens,Unknown+b.Unknown,Unit??b.Unit,Amount+b.Amount,
            Math.Min(First,b.First),Math.Max(Last,b.Last),timing);
    }
}

public class SessionAmount
{
    public long Tokens {get;private set;}
    public long Count {get;private set;}
    public long Unknown {get;private set;}
    public Dictionary<string,decimal> Cost {get;}=[];
    public long First {get;private set;}=long.MaxValue;
    public long Last {get;private set;}
    internal void Add(BranchSlice s)
    {
        Count+=s.Count;Tokens+=s.Tokens;Unknown+=s.Unknown;
        First=Math.Min(First,s.First);Last=Math.Max(Last,s.Last);
        if(s.Unit!=null)Cost[s.Unit]=Cost.GetValueOrDefault(s.Unit)+s.Amount;
    }
}
public sealed class SessionCost(string source,string day,long serial,long started,long now):SessionAmount
{
    public string Source=>source;
    public string Day=>day;
    public long Serial=>serial;
    public long Started=>started;
    public string Model {get;private set;}="";
    public string State=>Rules.Activity(now-Last);
    public SortedDictionary<long,SessionAmount> Branches {get;}=[];
    SessionTiming? timing=new();
    public decimal? Rate=>timing?.Rate;
    public decimal? Tps=>timing?.Value;
    public string? Basis=>timing?.Basis;
    public decimal? AverageTps=>timing?.Average.Value;
    public string? AverageBasis=>timing?.Average.Basis;

    internal void IncludeFact(long number,string model,long at,Tokens tokens,long? duration,long? started,long? estimate,long? end,
        decimal? amount,string? unit)
    {
        timing?.Add(tokens,duration,started,at,estimate,end,source=="Codex"?number:0);
        Accumulate(number,model,new(1,tokens.Input+tokens.Output,amount==null?1:0,amount==null?null:unit,amount??0,at,at));
    }
    internal void Include(long number,string model,BranchSlice item)
    {
        if(item.Timing==null)timing=null;
        else {if(source=="Codex")item.Timing.WindowBranch=number;timing?.Merge(item.Timing);}
        Accumulate(number,model,item);
    }
    void Accumulate(long number,string model,BranchSlice item)
    {
        if(!Branches.TryGetValue(number,out var branch))Branches[number]=branch=new();
        if(item.Last>=Last)Model=model;
        branch.Add(item);Add(item);
    }
}
public record SessionPage(string From,string To,int Page,bool More,SessionCost[] Sessions,long Unassigned);
