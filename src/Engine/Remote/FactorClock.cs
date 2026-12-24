namespace Deck;

public sealed class FactorClock(Ledger ledger,TimeProvider time,Func<Binding,FactorLink,CancellationToken,Task<SiteRatio>> fetch):IAsyncDisposable
{
    readonly object gate=new();
    readonly Dictionary<string,(Task Task,CancellationTokenSource Request)> pending=[];
    readonly CancellationTokenSource stop=new();
    ITimer? timer;
    bool periodicEnabled;
    public event Action<string,string?>? Changed;
    public bool Busy
    {
        get
        {
            if(!System.Threading.Monitor.TryEnter(gate))return true;
            try{return pending.Values.Any(p=>!p.Task.IsCompleted);}
            finally{System.Threading.Monitor.Exit(gate);}
        }
    }
    readonly Dictionary<string,long> deadlines=[];
    public void Start()
    {
        ledger.ScheduleChanged+=Rearm;
        Rearm();
    }
    void Rearm()
    {
        lock(gate)
        {
            if(stop.IsCancellationRequested)return;
            var links=ledger.Links();
            var active=links.Select(l=>Ledger.FactorKey(l.Provider,l.Revision??l.Group)).ToHashSet();
            foreach(var (key,job) in pending.ToArray())
                if(!active.Contains(key))
                {
                    job.Request.Cancel();
                    if(job.Task.IsCompleted){pending.Remove(key);job.Request.Dispose();}
                }
            foreach(var key in deadlines.Keys.Where(key=>!active.Contains(key)).ToArray())
                deadlines.Remove(key);
            var enabled=links.Any(l=>l.Enabled);
            if(enabled==periodicEnabled)return;
            periodicEnabled=enabled;
            if(!enabled){timer?.Dispose();timer=null;return;}
            timer=time.CreateTimer(_=>Tick(),null,Timeout.InfiniteTimeSpan,Timeout.InfiniteTimeSpan);
            var first=TimeSpan.FromMilliseconds(60000-time.GetUtcNow().ToUnixTimeMilliseconds()%60000);
            timer?.Change(enabled?first:Timeout.InfiniteTimeSpan,enabled?TimeSpan.FromMinutes(1):Timeout.InfiniteTimeSpan);
        }
    }
    public void Tick()
    {
        lock(gate)
        {
            if(stop.IsCancellationRequested || timer!=null && !periodicEnabled)return;
            foreach(var link in ledger.Links())
            {
                if(!link.Enabled || link.Checked>0 && ledger.Now>=link.Checked && ledger.Now-link.Checked<1800000)continue;
                var key=Ledger.FactorKey(link.Provider,link.Revision??link.Group);
                if(pending.ContainsKey(key) || deadlines.GetValueOrDefault(key)>time.GetTimestamp())continue;
                if(ledger.GroupActive(link.Provider,link.Group)) _=Check(link.Provider,link.Group,false,true);
            }
        }
    }
    public Task Check(string provider,string group,bool manual=false,bool periodic=false)
    {
        lock(gate)
        {
            if(stop.IsCancellationRequested) return Task.CompletedTask;
            var link=ledger.Links().SingleOrDefault(l=>l.Provider==provider&&l.Group==group);
            if(link?.TokenId==null || !manual && !link.Enabled || ledger.FactorAccount(link) is not Binding account) return Task.CompletedTask;
            var key=Ledger.FactorKey(provider,link.Revision??group);
            if(pending.TryGetValue(key,out var old) && !old.Task.IsCompleted)return old.Task;
            if(periodic && deadlines.GetValueOrDefault(key)>time.GetTimestamp())return Task.CompletedTask;
            var request=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            var task=Task.Run(async ()=>
            {
                SiteRatio? reading=null;
                string? error=null;
                try { reading=await fetch(account,link,request.Token); }
                catch(Exception ex) { if(RemoteClient.Unauthorized(ex))ledger.RevokeIfCurrent(account); error=RemoteClient.Failure(ex); }
                if(request.IsCancellationRequested) return;
                ledger.Apply(link,reading,error);
                Changed?.Invoke(provider,link.GroupId);
            });
            pending[key]=(task,request);
            deadlines[key]=time.GetTimestamp()+1800*time.TimestampFrequency;
            _=task.ContinueWith(done=>{
                lock(gate)
                {
                    if(pending.TryGetValue(key,out var live) && live.Task==done)pending.Remove(key);
                    request.Dispose();
                }
            },TaskScheduler.Default);
            return task;
        }
    }
    internal Task Wait(){lock(gate)return Task.WhenAll(pending.Values.Select(x=>x.Task));}
    public async ValueTask DisposeAsync()
    {
        ledger.ScheduleChanged-=Rearm;
        lock(gate){stop.Cancel();timer?.Dispose();}
        await Wait();lock(gate){pending.Clear();deadlines.Clear();stop.Dispose();}
    }
}
