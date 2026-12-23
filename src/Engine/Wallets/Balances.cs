namespace Deck;

public sealed partial class Ledger
{
    // Store identities and activity only. Amounts always come from the current binding.
    sealed record TraySlot(string Provider,string Binding,long At);
    TraySlot[] TraySlots() => One("SELECT v FROM config WHERE k='tray-slots'") is string data
        ? Unpack<TraySlot[]>(data) : [];

    void RememberTrayActivity(IEnumerable<(string Provider,long At)> activity)
    {
        var cutoff=Now-480000;
        List<TraySlot>? slots=null;
        bool changed=false;
        foreach(var (provider,at) in activity.OrderBy(x=>x.At))
        {
            if(at<=0 || at<=cutoff || Remote(provider) is not Binding binding)continue;
            slots??=TraySlots().Where(s=>Remote(s.Provider)?.Id==s.Binding).ToList();
            var index=slots.FindIndex(s=>s.Provider==provider);
            if(index<0 && slots.Count==3)
                index=slots.IndexOf(slots.MinBy(s=>s.At)!);
            if(index>=0 && slots[index].At>at)continue;
            var next=new TraySlot(provider,binding.Id,at);
            if(index<0)slots.Add(next);
            else if(slots[index]==next)continue;
            else slots[index]=next;
            changed=true;
        }
        if(changed)Put("tray-slots",slots);
    }
    void ForgetTraySlot(string provider)
    {
        var slots=TraySlots();
        if(slots.Any(s=>s.Provider==provider))Put("tray-slots",slots.Where(s=>s.Provider!=provider).ToArray());
    }
    long LatestUse(string provider) => (long?)One("""
        SELECT at FROM facts WHERE provider=$0 AND branch IS NOT NULL ORDER BY at DESC LIMIT 1
        """,provider)??0;

    public void InitializeTray()
    {
        // Seed upgraded ledgers once, before the first scheduled scan.
        lock(gate)
        {
            if(One("SELECT 1 FROM config WHERE k='tray-slots'")!=null)return;
            var activity=Bindings().Select(b=>(b.Provider,LatestUse(b.Provider))).ToArray();
            if(activity.Length>0)Write(()=>RememberTrayActivity(activity));
        }
    }

    public string[] ActiveBalances()
    {
        lock (gate)
        {
            var lines=new List<string>();
            foreach(var slot in TraySlots())
            {
                var remote=Remote(slot.Provider);
                if(remote==null || remote.Id!=slot.Binding)continue;
                var p=Find<Provider>("providers",slot.Provider);
                if(p.State!="active")continue;
                var value=Available(remote,()=>WalletOf(p.Id).Balance);
                lines.Add($"{p.Name} · {value.Source} {decimal.Round(value.Amount,2,MidpointRounding.ToZero):0.00} {p.Currency}");
            }
            return lines.ToArray();
        }
    }

    static (decimal Amount,string Source) Available(Binding? binding,Func<decimal> local) =>
        binding is {Stale:false,Last:Reading last} ? (last.Balance,"远程") :
        (local(),binding is {Stale:true}?"本地回退":"本地估算");
}
