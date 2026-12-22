namespace Deck;

public sealed partial class Ledger
{
    static string CodexSignature(Usage u)=>Pack(new {u.Session,u.Turn,u.Model,u.Tokens});

    // Pair equivalent native and cumulative evidence once, including after rotation or restart.
    // A second native response with identical counts is still an independent request.
    bool PairCodex(Usage u,Contributions batch)
    {
        var side=u.Response==null?"snapshot":"response";
        var key=u.Response??u.Key;
        var fact=One($"SELECT fact FROM codex_pairs WHERE {side}=$0",key);
        if(fact==null)
        {
            fact=One($"SELECT fact FROM codex_pairs WHERE signature=$0 AND {side} IS NULL ORDER BY fact LIMIT 1",CodexSignature(u));
            if(fact==null && oldSpellings.TryGetValue(u.Model,out var prior))
                fact=One($"SELECT fact FROM codex_pairs WHERE signature=$0 AND {side} IS NULL ORDER BY fact LIMIT 1",CodexSignature(u with {Model=prior}));
            if(fact==null) return false;
            Run($"UPDATE codex_pairs SET {side}=$0 WHERE fact=$1",key,fact);
            Run("INSERT OR IGNORE INTO seen VALUES('Codex',$0)",key);
        }
        if(!u.Compact || One("SELECT data FROM facts WHERE id=$0",fact) is not string json) return true;
        var f=Unpack<Fact>(json);
        if(f.U.Compact || CodexSignature(f.U with {Model=Rules.ModelId(f.U.Model)})!=CodexSignature(u)) return true;
        var updated=f with { U=f.U with { Compact=true },Revision=f.Revision+1 };
        Run("UPDATE facts SET data=$0 WHERE id=$1",Pack(updated),fact);
        FlushBatch(batch);
        Dirty(f.Day,f.Source,f.U.Model,f.Provider??"",f.Version??"",f.Branch==null?1:0);
        var args=new object?[]{f.Day,Rules.Local(f.U.At,f.Offset).Hour,f.Source,f.U.Model,f.Provider??"",f.Version??"",f.Branch==null?1:0};
        const string where=" WHERE day=$0 AND hour=$1 AND source=$2 AND model=$3 AND provider=$4 AND version=$5 AND history=$6";
        var bucket=Unpack<Totals>(One("SELECT data FROM buckets"+where,args));
        if(f.Classified)
        {
            bucket.Classify(f.U.Tokens,false,-1);
            bucket.Classify(f.U.Tokens,true,1);
        }
        bucket.Compact++;
        if(f.Amount!=null && bucket.Priced!=null) bucket.Priced.Compact++;
        Run("UPDATE buckets SET data=$7"+where,[..args,Pack(bucket)]);
        // A late compact flag can change the analysis without adding a new request.
        charts.Remove(f.Source);
        var source=Get(f.Source);
        Put(f.Source,source with {Revision=source.Revision+1});
        return true;
    }
}
