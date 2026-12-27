using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    static BranchSlice CostSlice(Fact f)
    {
        var t=new SessionTiming();
        var u=f.U;
        t.Add(u.Tokens,u.Duration,u.Started,u.At,u.EstimateMs,u.OutputEnd);
        return new(1,u.Tokens.Input+u.Tokens.Output,f.Amount==null?1:0,
            f.Amount!=null?f.Currency:null,f.Amount??0,u.At,u.At,t);
    }
    void Archive(long branch,string day,string model,string provider,string version,BranchSlice slice)
    {
        var old=One("""
            SELECT data FROM branch_archive WHERE branch=$0 AND day=$1 AND model=$2 AND provider=$3 AND version=$4
            """,branch,day,model,provider,version);
        if(old!=null)slice=slice.Add(Unpack<BranchSlice>(old));
        Run("INSERT OR REPLACE INTO branch_archive VALUES($0,$1,$2,$3,$4,$5,$6)",branch,day,model,provider,version,slice.Count,Pack(slice));
    }
    void MergeArchive(long branch,long retired)
    {
        foreach(var r in Rows("SELECT day,model,provider,version,data FROM branch_archive WHERE branch=$0",retired))
            Archive(branch,(string)r[0]!, (string)r[1]!, (string)r[2]!, (string)r[3]!,Unpack<BranchSlice>(r[4]));
        Run("DELETE FROM branch_archive WHERE branch=$0",retired);
    }
}
