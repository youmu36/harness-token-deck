namespace Deck;

public sealed class BalanceClock(Ledger ledger,TimeProvider time,Func<Binding,CancellationToken,Task<Reading>> query) : IAsyncDisposable
{
    sealed class Slot
    {
        public long Due;
        public long? Retry;
        public int Attempts;
        public long? Silence;
        public bool Active=>Silence!=null;
        public bool Running;
        public bool AwaitSilence;
        public int Interval;
        public Task Job=Task.CompletedTask;
        public CancellationTokenSource? Request;
    }
    readonly object sync=new();
    readonly Dictionary<string,Slot> slots=[];
    readonly CancellationTokenSource stop=new();
    ITimer? timer;
    long Now=>time.GetTimestamp();
    long Seconds(int n)=>n*time.TimestampFrequency;
    public event Action? Changed;
    public event Action<BalanceWarning>? Warning;
    // A working-set check on the UI thread must never wait behind ledger access.
    public bool Busy
    {
        get
        {
            if(!System.Threading.Monitor.TryEnter(sync))return true;
            try{return slots.Values.Any(s=>s.Running);}
            finally{System.Threading.Monitor.Exit(sync);}
        }
    }
    // Older builds could pause a valid binding after a timeout and a single login
    // failure. Recheck those bindings once on upgrade.
    static bool AwaitingLogin(Binding b)=>b.NeedsLogin && b.LoginFailures>=2;

    public void Start()
    {
        lock(sync)
        {
            started=true;
            ledger.ScheduleChanged+=Recalculate;
            ledger.ActivityChanged+=Activity;
            int delay=3;
            foreach(var b in ledger.Bindings())
            {
                if(AwaitingLogin(b))continue;
                ledger.RemoteState(b,"等待启动同步");
                var silence=Silence(b);
                slots[b.Id]=new(){Due=Now+Seconds(delay++),Silence=silence,Interval=silence!=null?ledger.Settings.Interval:5};
            }
            Arm();
        }
    }
    long? Silence(Binding b)=>ledger.ActiveUntil(b.Provider) is long at?
        Now+Math.Max(0,at-ledger.Now)*time.TimestampFrequency/1000:null;
    bool started;
    void Arm()
    {
        if(!started || stop.IsCancellationRequested)return;
        if(slots.Count==0){timer?.Dispose();timer=null;return;}
        timer??=time.CreateTimer(_=>Tick(),null,Timeout.InfiniteTimeSpan,Timeout.InfiniteTimeSpan);
        long next=long.MaxValue;
        foreach(var slot in slots.Values)
        {
            if(slot.Running)continue;
            next=Math.Min(next,Math.Min(slot.Due,Math.Min(slot.Retry??long.MaxValue,slot.Silence??long.MaxValue)));
        }
        timer.Change(next==long.MaxValue?Timeout.InfiniteTimeSpan:
            TimeSpan.FromMilliseconds(Math.Max(1,Math.Ceiling((next-Now)*1000d/time.TimestampFrequency))),Timeout.InfiniteTimeSpan);
    }
    public Task Refresh(string provider,bool manual=true)
    {
        lock(sync)
        {
            if(stop.IsCancellationRequested || ledger.Remote(provider) is not Binding b || !manual && AwaitingLogin(b))
                return Task.CompletedTask;
            var task=Schedule(b,true);
            Arm();
            return task;
        }
    }
    void Activity()
    {
        lock(sync)if(slots.Count>0)Recalculate();
    }
    public void Tick()
    {
        lock(sync)
        {
            if(stop.IsCancellationRequested)return;
            if((slots.Count==0 && !started) || slots.Values.Any(s=>!s.Running && (s.Due<=Now || s.Silence<=Now || s.Retry<=Now)))Recalculate();
            else Arm();
        }
    }
    void Recalculate()
    {
        lock(sync)
        {
            if(stop.IsCancellationRequested)return;
            var bindings=ledger.Bindings().Where(b=>!AwaitingLogin(b)).ToArray();
            foreach(var (key,slot) in slots.ToArray())
                if(bindings.All(b=>b.Id!=key))
                {
                    slot.Request?.Cancel();
                    if(!slot.Running)slots.Remove(key);
                }
            foreach(var b in bindings)_=Schedule(b,false);
            Arm();
        }
    }
    Task Schedule(Binding b,bool force)
    {
        if(!slots.TryGetValue(b.Id,out var s))
        {
            slots[b.Id]=s=new();
            // A just-verified candidate already has the first observation.
            if(b.Last!=null && !force && started)s.Due=Now+Seconds(60*(ledger.Active(b.Provider)?ledger.Settings.Interval:5));
        }
        var silence=Silence(b);
        bool active=silence!=null;
        int interval=active?ledger.Settings.Interval:5;
        if(s.Active && !active){s.AwaitSilence=true;s.Due=Now+Seconds(300);}
        if(active)s.AwaitSilence=false;
        if(s.Interval!=interval && active && s.Interval!=0)s.Due=Math.Min(s.Due,Now+Seconds(interval*60));
        s.Silence=silence;s.Interval=interval;
        if(s.Running)
        {
            return s.Job;
        }
        if(s.AwaitSilence && ledger.CaughtUp(b.Provider)){force=true;s.AwaitSilence=false;}
        if(force || Now>=s.Due)
        {
            s.Due=Now+Seconds(interval*60);
            s.Attempts=0;
        }
        else if(s.Retry==null || Now<s.Retry)return Task.CompletedTask;
        s.Retry=null;
        s.Attempts++;
        s.Running=true;
        var request=s.Request=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        s.Job=Task.Run(async ()=>
        {
            bool retry=false;
            BalanceWarning? warning=null;
            try
            {
                var reading=(await query(b,request.Token)) with {At=ledger.Now};
                if(!request.IsCancellationRequested)ledger.Observe(b,reading);
            }
            catch(Exception ex) when(!request.IsCancellationRequested)
            {
                bool transient=ex is OperationCanceledException or TimeoutException ||
                    ex is HttpRequestException h && (h.StatusCode==null || (int)h.StatusCode>=500 || (int)h.StatusCode is 408 or 429);
                retry=transient && interval>=3 && s.Attempts<3;
                warning=ledger.RecordBalanceFailure(b,ex,retry);
            }
            catch(Exception) when(request.IsCancellationRequested){ }
            finally
            {
                lock(sync)
                {
                    s.Request=null;request.Dispose();s.Running=false;
                    if(!stop.IsCancellationRequested)
                    {
                        if(ledger.Remote(b.Provider) is not {} live || live.Id!=b.Id || AwaitingLogin(live))slots.Remove(b.Id);
                        else if(s.AwaitSilence && ledger.CaughtUp(b.Provider))s.Due=Now;
                        else if(retry && s.Interval>=3)s.Retry=Now+Seconds(15);
                        Arm();
                    }
                }
            }
            if(!stop.IsCancellationRequested)
            {
                if(warning!=null)Warning?.Invoke(warning);
                Changed?.Invoke();
            }
        });
        var job=s.Job;
        _=job.ContinueWith(done=>{
            lock(sync)if(s.Job==done)s.Job=Task.CompletedTask;
        },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        return job;
    }
    internal Task Wait() { lock(sync) return Task.WhenAll(slots.Values.Select(s=>s.Job)); }
    public async ValueTask DisposeAsync()
    {
        ledger.ScheduleChanged-=Recalculate;
        ledger.ActivityChanged-=Activity;
        lock(sync){stop.Cancel();timer?.Dispose();}
        try {await Wait();} catch(Exception) when(stop.IsCancellationRequested) { }
        stop.Dispose();
    }
}
