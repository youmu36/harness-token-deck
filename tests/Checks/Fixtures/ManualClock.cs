sealed class ManualClock : TimeProvider
{
    DateTimeOffset current = DateTimeOffset.UnixEpoch;
    public override DateTimeOffset GetUtcNow() => current;
    public override long GetTimestamp() => current.UtcTicks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public void Step(double seconds)
    {
        current=current.AddMilliseconds(Math.Round(seconds*1000));
        // A callback may install another timer. New timers fire on a later step.
        foreach(var timer in Timers.ToArray())timer.Fire();
    }
    public void Set(string date) => current = DateTimeOffset.Parse(date);

    internal readonly List<Alarm> Timers=[];
    public override ITimer CreateTimer(TimerCallback callback,object? state,TimeSpan dueTime,TimeSpan period)
    {
        var timer=new Alarm(this,callback,state);
        Timers.Add(timer);
        timer.Change(dueTime,period);
        return timer;
    }
    internal sealed class Alarm(ManualClock time,TimerCallback callback,object? state):ITimer
    {
        public DateTimeOffset? Due;
        public TimeSpan Period;
        public int Calls;
        public bool Change(TimeSpan dueTime,TimeSpan period)
        {
            Period=period;
            Due=dueTime==Timeout.InfiniteTimeSpan?null:time.GetUtcNow()+dueTime;
            return true;
        }
        public void Fire()
        {
            if(Due==null || Due>time.GetUtcNow())return;
            Change(Period,Period);Calls++;callback(state);
        }
        public void Dispose() { Due=null; time.Timers.Remove(this); }
        public ValueTask DisposeAsync(){Dispose();return default;}
    }
}
