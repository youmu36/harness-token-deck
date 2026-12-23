using static Deck.Rules;
using System.Globalization;
using System.Text.Json;

namespace Deck;

public sealed partial class Ledger
{
    public bool Active(string id)=>ActiveUntil(id)!=null;
    internal long? ActiveUntil(string id)
    {
        lock(gate) return (long?)One("""
            SELECT b.last+480000 FROM branches b WHERE b.last>$1
            AND EXISTS(SELECT 1 FROM facts INDEXED BY sessions WHERE branch=b.id AND provider=$0)
            ORDER BY b.last DESC LIMIT 1
            """,id,Now-480000);
    }
    public bool CaughtUp(string id)
    {
        lock(gate) return All.Where(s=>s.Root!="" && (!s.Reviewed||s.Paused||s.Behind)).All(s=>
            (s.Version==null || Find<Edition>("versions",s.Version).Provider!=id) &&
            (s.AutoGroup || !Assigned(s.Name).Any(a=>One("SELECT 1 FROM price_groups WHERE id=$0 AND provider=$1",a.Group,id)!=null)) &&
            (!s.AutoGroup || !Routes(s.Name).Any(r=>(r.GroupId??r.Matched) is string group &&
                One("SELECT 1 FROM price_groups WHERE id=$0 AND provider=$1",group,id)!=null)) &&
            One("SELECT 1 FROM facts WHERE provider=$0 AND source=$1 AND branch IS NOT NULL AND settled=0 LIMIT 1",id,s.Name)==null);
    }
    public void RemoteState(Binding binding,string state,bool failed=false)=>Write(()=>
    {
        if(Remote(binding.Provider) is Binding current && current.Id==binding.Id)
            Put("binding:"+binding.Provider,current with { State=state,Stale=failed||current.Stale });
    });
}
