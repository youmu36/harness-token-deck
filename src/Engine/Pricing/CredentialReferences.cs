using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    sealed record ConfirmedKey(string Group,string Revision,long Since);
    static string ReferenceKey(string source,CredentialReference reference)=>"confirmed-key:"+source+":"+Pack(reference);
    public void ConfirmReference(string name,string tag,long number,string group)=>Write(()=>
    {
        var s=Get(name);
        Require(s.AutoGroup && !s.Paused && s.Reviewed && Deck.Sources.SourceCatalog.For(name).Automatic);
        var route=Routes(name).SingleOrDefault(x=>x.Tag==tag);
        Require(route!=null && route.Reference==number && route.Matched==group && route.Notice==null,"请先核对完整密钥与请求编号");
        var link=Links().Single(x=>x.GroupId==group && x.TokenId==number && Eligible(x));
        var key=ReferenceKey(name,new(tag,number));
        if(One("SELECT v FROM config WHERE k=$0",key) is string old && Unpack<ConfirmedKey>(old) is {} prior &&
            prior.Group==group && prior.Revision==link.Revision)return;
        Put(key,new ConfirmedKey(group,link.Revision!,Now));
        Put(name,s with {Revision=s.Revision+1});
    });
    ConfirmedKey? ConfirmedReference(Source s,CredentialReference reference,Usage u)
    {
        if(One("SELECT v FROM config WHERE k=$0",ReferenceKey(s.Name,reference)) is not string data)return null;
        var proof=Unpack<ConfirmedKey>(data);
        if(u.Started>u.At || u.At<proof.Since || u.Started<proof.Since || u.At>Now || u.RoutingUncertain)return null;
        return Links().Any(l=>l.GroupId==proof.Group && l.TokenId==reference.Number && l.Revision==proof.Revision && Eligible(l))?proof:null;
    }

    // Reconcile only after opt-in. Never read client settings during manual collection.
    void FindReferenceConflicts(Source s)
    {
        if(One("SELECT 1 FROM config WHERE k LIKE $0 LIMIT 1","confirmed-key:"+s.Name+":%")==null)return;
        foreach(var row in StreamRows("""
            SELECT f.id,f.data,h.group_id FROM branches b JOIN facts f ON f.branch=b.id
            LEFT JOIN price_history h ON h.version=f.version LEFT JOIN route_proof r ON r.fact=f.id
            WHERE b.source=$0 AND b.day BETWEEN $1 AND $2 AND r.fact IS NULL AND f.version IS NOT NULL
            AND instr(f.data,'"credential":')>0
            """,default,s.Name,DayAgo(6),DayAgo(0)))
        {
            var u=Unpack<Fact>(row[1]).U;
            if(u.Credential is not {} c || ConfirmedReference(s,c,u) is not {} proof || proof.Group==row[2] as string)continue;
            foreach(var entry in StreamRows("""
                SELECT v.data FROM price_history h JOIN versions v ON v.id=h.version WHERE h.group_id=$0 ORDER BY h.seq DESC
                """,default,proof.Group))
            {
                var v=Unpack<Edition>(entry[0]);
                if(v.At>u.At)continue;
                if(!(u.Started<v.At))Run("INSERT OR IGNORE INTO route_proof VALUES($0,$1,$2,$3)",row[0],v.Id,c.Tag,proof.Since);
                break;
            }
        }
    }
}
