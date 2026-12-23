using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    readonly record struct BucketId(string Day,int Hour,string Source,string Model,string Provider,string Version,int History)
    {
        internal static BucketId For(Fact f) => new(f.Day,Local(f.U.At,f.Offset).Hour,
            f.Source,f.U.Model,f.Provider??"",f.Version??"",f.Branch==null?1:0);
        public object[] Args=>[Day,Hour,Source,Model,Provider,Version,History];
    }
    const string BucketMatch=" WHERE day=$0 AND hour=$1 AND source=$2 AND model=$3 AND provider=$4 AND version=$5 AND history=$6";

    Totals HourBucket(Fact f,Contributions batch)
    {
        var key=BucketId.For(f);
        if(!batch.Hours.TryGetValue(key,out var b))
        {
            if(batch.Hours.Count>=128)FlushBatch(batch);
            batch.Hours[key]=b=One("SELECT data FROM buckets"+BucketMatch,key.Args) is string data?Unpack<Totals>(data):new();
        }
        return b;
    }

    void FlushHours(Contributions batch)
    {
        foreach(var (id,total) in batch.Hours)
        {
            if(total.Count==0)Run("DELETE FROM buckets"+BucketMatch,id.Args);
            else Run("INSERT OR REPLACE INTO buckets VALUES($0,$1,$2,$3,$4,$5,$6,$7)",[..id.Args,Pack(total)]);
            Dirty(id.Day,id.Source,id.Model,id.Provider,id.Version,id.History);
        }
        batch.Hours.Clear();
    }
}
