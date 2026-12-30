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
                if(remote==null?!Period(slot.Provider).Remote:remote.Id!=slot.Binding)continue;
                var p=Find<Provider>("providers",slot.Provider);
                if(p.State!="active")continue;
                var value=BalanceValue(p.Id);
                lines.Add($"{p.Name} · {value.Source} {decimal.Round(value.Amount,2,MidpointRounding.ToZero):0.00} {p.Currency}");
            }
            return lines.ToArray();
        }
    }

    internal readonly record struct DisplayBalance(decimal Amount,string Source,LoginOrigin? PreviousSite=null);
    internal DisplayBalance BalanceValue(string provider)
    {
        lock(gate)return Available(provider,Remote(provider),()=>WalletOf(provider).Balance);
    }

    DisplayBalance Available(string provider,Binding? binding,Func<decimal> local)
    {
        if(syncSpace!=null && Period(provider) is {Remote:true} state && SharedRemote(state) is {} view)
        {
            var source=state.Replica?"云端只读副本":"共享站点余额";
            if(view.Total.BalanceConflict)source+=" · 读数冲突待复核";
            else if(view.Origin!=null)source+=" · "+view.Origin;
            else source+=" · 暂无新读数";
            if(binding?.Stale==true && view.Origin=="本机")source+=" · 已过期";
            return new(view.Total.Balance??state.Data.Last!.Balance,source,binding==null?state.Data.Site:null);
        }
        if(binding?.Last is {} reading)return new(reading.Balance,binding.Stale?"远程 · 已过期":"远程");
        if(One("SELECT status FROM wallet_state WHERE provider=$0",provider) is string status && status!="local")
        {
            var period=Period(provider);
            if(period.Replica)
            {
                var book=ActiveLink(period) is {Modern:true} link?Packets(link.WalletId):[];
                var latest=book.Length>0?LatestBook(book):One("SELECT v FROM config WHERE k=$0","stopped-reading:"+period.Id)
                    is string json?Unpack<CloudWallet>(json):null;
                if(latest!=null)return new(latest.Balance??period.Data.Last!.Balance,
                    latest.Balance==null?"云端未共享余额":book.Length==0?"云端快照 · 已停止更新":"云端余额");
                return new(Stopped(period)?.Balance??period.Data.Last!.Balance,"云端快照 · 已停止更新");
            }
            return new(period.Data.Last!.Balance,"远程 · 待登录",period.Data.Site);
        }
        if(Imported(provider) is {} copy)
            return new(WalletOf(provider).Balance+copy.Delta.Balance,copy.Conflicts>0?"跨设备钱包 · 待复核":"跨设备钱包");
        return new(local(),"本地估算");
    }
}
