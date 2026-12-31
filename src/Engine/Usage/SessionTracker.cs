using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Globalization;
using Deck.Sources;
using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    Usage EstimateTiming(string source,Usage u,long? branch)
    {
        if(source=="Codex" && u.Tokens.Output>0)
        {
            var end=u.OutputEnd??u.At;
            var span=u.EstimateMs??(end-u.Started);
            if(u.Duration==0)return u; // interrupted, ambiguous or out of order
            if(branch!=null && One("SELECT 1 FROM branches WHERE id=$0 AND first=$1 AND number>1",branch,u.At)!=null)
            {
                var prior=(long?)One("SELECT max(last) FROM branches WHERE source='Codex' AND raw=$0 AND last<$1",u.Session,u.At);
                // Eight minutes resets the picker, not the maximum length of a request.
                if(span>=1000 && end-span>=prior)
                    return u with {Duration=null,EstimateMs=span};
                if(u.Started==null && u.Duration is >=1000 && u.Turn==null && u.Response==null)return u;
                return u with {Duration=0,EstimateMs=null};
            }
            // A short, flushed tail cannot reliably time the entire billed output.
            if(u.Duration>0 && span-u.Duration>=60000 && u.Duration<=span/2)
                return u with {Duration=null,EstimateMs=span};
            if(u.Duration!=null)return u.EstimateMs==null?u:u with {EstimateMs=null};
            if(u.Turn!=null || u.Response!=null)
            {
                // Bare log timestamps below the existing 1s request threshold are not
                // reliable stream measurements. Keep the bill out of the speed sample.
                return span>=1000?u:u with {Duration=0,EstimateMs=null};
            }
        }
        if(u.Duration!=null || u.Tokens.Output==0 || (u.OutputEnd??u.At)-u.Started>=1000)return u;
        // Only the preceding output of this uninterrupted branch can anchor a rough interval.
        // Batch ingestion, a restart and an out-of-order replay never create a new clock.
        long duration=60000;
        if(branch!=null && One("SELECT data FROM facts WHERE branch=$0 ORDER BY at DESC,id DESC LIMIT 1",branch) is string json)
        {
            var previous=Unpack<Fact>(json).U;
            var gap=u.At-previous.At;
            if(previous.Model==u.Model && previous.Tokens.Output>0 && previous.Duration is not <100 && gap is >=1000 and <480000)
                duration=Math.Min(duration,gap);
        }
        return u with {EstimateMs=duration};
    }
    long Branch(string source, Usage u, string day,int offset,out string session)
    {
        var prev = Rows("SELECT id,session,number,last FROM branches WHERE source=$0 AND raw=$1 AND first<=$2 ORDER BY last DESC LIMIT 1", source,u.Session,u.At).FirstOrDefault();
        var next = Rows("SELECT id,session,number,first,last,model FROM branches WHERE source=$0 AND raw=$1 AND first>$2 AND first<$3 ORDER BY first LIMIT 1", source,u.Session,u.At,u.At+3600000).FirstOrDefault();
        var gap=prev==null ? long.MaxValue : u.At-(long)prev[3]!;
        session=gap<3600000 ? (string)prev![1]! : next!=null ? (string)next[1]! : Id();
        var number=gap<3600000 ? (long)prev![2]! : 0;
        if(next==null && gap<480000)
        {
            if(gap>=0) Run("UPDATE branches SET last=$0,model=$1 WHERE id=$2",u.At,u.Model,prev![0]);
            if(u.Started<u.At) NumberSession(source,session,u,offset);
            return (long)prev![0]!;
        }
        if(next!=null && (string)next[1]! != session)
        {
            MergeSpeeds(session,(string)next[1]!);
            RetireNumber((string)next[1]!,session);
            summaries.Remove(source);
            Run("UPDATE branches SET session=$0 WHERE session=$1",session,next[1]);
        }
        long branch;
        if(next!=null && (long)next[3]!-u.At<480000)
        {
            if(gap<480000)
            {
                // A late event can join two branches. Correct both the index and the saved fact atomically.
                branch=(long)prev![0]!;
                Run("UPDATE branches SET last=$0,model=$1 WHERE id=$2",next[4],next[5],branch);
                foreach(var r in Rows("SELECT id,data FROM facts WHERE branch=$0",next[0]))
                    Run("UPDATE facts SET branch=$0,data=$1 WHERE id=$2",branch,Pack(Unpack<Fact>(r[1]) with { Branch=branch }),r[0]);
                MergePostings(branch,(long)next[0]!);
                MergeArchive(branch,(long)next[0]!);
                Run("DELETE FROM branches WHERE id=$0",next[0]);
            }
            else
            {
                branch=(long)next[0]!;
                Run("UPDATE branches SET first=$0,day=$1 WHERE id=$2",u.At,day,branch);
            }
        }
        else if(gap<480000)
        {
            branch=(long)prev![0]!;
            if(gap>=0) Run("UPDATE branches SET last=$0,model=$1 WHERE id=$2",u.At,u.Model,branch);
        }
        else
        {
            Run("INSERT INTO branches(source,raw,session,number,first,last,day,model) VALUES($0,$1,$2,$3,$4,$4,$5,$6)",source,u.Session,session,number+1,u.At,day,u.Model);
            branch=(long)One("SELECT last_insert_rowid()")!;
        }
        if(next!=null)
        {
            int ordinal=0;
            foreach(var r in Rows("SELECT id FROM branches WHERE session=$0 ORDER BY first",session))
                Run("UPDATE branches SET number=$0 WHERE id=$1",++ordinal,r[0]);
        }
        NumberSession(source,session,u,offset);
        return branch;
    }
}
