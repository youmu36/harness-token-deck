namespace Deck;

public sealed class BalanceClock(Ledger ledger,TimeProvider time,Func<Binding,CancellationToken,Task<Reading>> query) : IAsyncDisposable
{
    sealed class Slot
    {
        public long Due;
        public long? Retry;
        public bool Startup;
        public long LastUse;
        public Reading? Unsaved;
        public long? Silence;
        public bool Active=>Silence!=null;
        public bool Running;
        public bool AwaitSilence;
        public int Interval;
        public Task Job=Task.CompletedTask;
        public CancellationTokenSource? Request;
    }
    sealed class Window
    {
        public long Next;
        public int Limits;
        public Task Job=Task.CompletedTask;
    }
    readonly Dictionary<(string,string,string),Window> windows=[];
    static (string,string,string) Key(Binding b)=>(b.Address,b.Kind,b.User??b.Last?.AccountId?.ToString()??b.Id);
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
    static bool AwaitingLogin(Binding b)=>b.NeedsLogin || b.Paused;
    public void Start()
    {
        lock(sync)
        {
            ledger.BeginPollTracking();
            started=true;
            ledger.ScheduleChanged+=Recalculate;
            ledger.ActivityChanged+=Activity;
            int delay=3;
            foreach(var b in ledger.Bindings())
            {
                if(AwaitingLogin(b))continue;
                ledger.RemoteState(b,"等待启动同步");
                var silence=Silence(b);
                slots[b.Id]=new(){Due=Now+Seconds(delay++),Startup=true,LastUse=(ledger.ActiveUntil(b.Provider)??480000)-480000,Silence=silence,Interval=silence!=null?ledger.Settings.Interval:5};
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
            var task=Schedule(b,manual);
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
        if(active)s.LastUse=ledger.Now+(silence!.Value-Now)*1000/time.TimestampFrequency-480000;
        if(s.Active && !active)s.AwaitSilence=b.Last==null || b.Last.At<s.LastUse;
        if(active)s.AwaitSilence=false;
        if(s.Interval!=interval && active && s.Interval!=0)s.Due=Math.Min(s.Due,Now+Seconds(interval*60));
        s.Silence=silence;s.Interval=interval;
        if(s.Running)
        {
            return s.Job;
        }
        bool silenceCheck=s.AwaitSilence && ledger.CaughtUp(b.Provider);
        if(silenceCheck)s.AwaitSilence=false;
        bool due=Now>=s.Due;
        bool scheduled=due && !s.Startup && !force;
        bool extra=!due && s.Retry<=Now;
        if(!due && !extra && !force && !silenceCheck)return Task.CompletedTask;
        if(!windows.TryGetValue(Key(b),out var window))windows[Key(b)]=window=new();
        if(due)
        {
            s.Startup=false;
            s.Due=Now+Seconds(interval*60);
        }
        if(due || extra)s.Retry=null;
        if(window.Next>Now || !window.Job.IsCompleted || !due && s.Due-Now<Seconds(60))
        {
            if(force && window.Job.IsCompleted)
            {
                var next=Math.Max(window.Next,s.Due-Now<Seconds(60)?s.Due:Now);
                ledger.RemoteState(b,"查询冷却中 · "+Math.Max(1,(long)Math.Ceiling((next-Now)/(double)time.TimestampFrequency))+" 秒后可用");
            }
            ledger.PollCount(b,"skip");
            return window.Job;
        }
        window.Next=Now+Seconds(60);
        s.Running=true;
        var request=s.Request=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        window.Job=s.Job=Task.Run(async ()=>
        {
            bool retry=false;
            BalanceWarning? warning=null;
            try
            {
                if(s.Unsaved!=null)
                {
                    try{ledger.Observe(b,s.Unsaved);s.Unsaved=null;}
                    catch(Exception){ledger.RemoteState(b,"已读取，保存失败",true);}
                    return;
                }
                ledger.PollCount(b,scheduled?"scheduled":"extra");
                var reading=(await query(b,request.Token)) with {At=ledger.Now};
                if(request.IsCancellationRequested)return;
                window.Limits=0;
                try{ledger.Observe(b,reading);ledger.PollCount(b,"success");}
                catch(Exception)
                {
                    s.Unsaved=reading;
                    ledger.RemoteState(b,"已读取，保存失败",true);
                }
            }
            catch(Exception ex) when(!request.IsCancellationRequested)
            {
                bool transient=ex is OperationCanceledException or TimeoutException ||
                    ex is HttpRequestException h && (h.StatusCode==null || (int)h.StatusCode>=500 || (int)h.StatusCode==408);
                retry=scheduled && transient && interval>=3;
                if(ex is HttpRequestException {StatusCode:System.Net.HttpStatusCode.TooManyRequests})
                {
                    var delay=(ex as RateLimitException)?.Delay?.TotalSeconds??Math.Min(900,60<<Math.Min(4,window.Limits++));
                    lock(sync)window.Next=Math.Max(window.Next,Now+Seconds((int)Math.Clamp(Math.Ceiling(delay),60,86400)));
                    ledger.PollCount(b,"limited");
                }
                if(scheduled)ledger.PollCount(b,"failed");
                warning=ledger.RecordBalanceFailure(b,ex,retry,scheduled);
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
                        else if(retry && s.Interval>=3 && s.Due-Now>=Seconds(120))s.Retry=Now+Seconds(60);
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
            lock(sync)if(s.Job==done){s.Job=Task.CompletedTask;if(window.Job==done)window.Job=Task.CompletedTask;}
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
