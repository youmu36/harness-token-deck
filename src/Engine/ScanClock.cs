namespace Deck;

public record ScanState(long Round, long Deadline, bool Busy, string Status);

// Only this gate can start collection. Wall time is for display; admission uses the monotonic clock.
public sealed class ScanClock(TimeProvider time, Func<CancellationToken, string> collect,Func<CancellationToken,string>? manualCollect=null) : IAsyncDisposable
{
    readonly object gate = new();
    readonly CancellationTokenSource stop = new();
    readonly TimeSpan period = TimeSpan.FromSeconds(30);
    ITimer? wake;
    Task active = Task.CompletedTask;
    long start;
    ScanState state = new(0, 0, false, "尚未更新");
    public event Action<ScanState>? Changed;
    public ScanState State { get { lock (gate) return state; } }
    public Task Completion { get { lock (gate) return active; } }
    public ScanState Request(bool manual = true)
    {
        lock (gate)
        {
            if (stop.IsCancellationRequested) return state;
            var elapsed = time.GetElapsedTime(start);
            if (state.Round > 0 && manual && elapsed.TotalSeconds < 1) return state;
            if (state.Round > 0 && !manual && elapsed < period)
            {
                // A one-shot OS timer can fire fractionally early. Do not lose the next tick.
                wake?.Change(TimeSpan.FromMilliseconds(Math.Max(1, Math.Ceiling((period - elapsed).TotalMilliseconds))), Timeout.InfiniteTimeSpan);
                return state;
            }
            if (state.Busy)
            {
                if (!manual) wake?.Change(period, Timeout.InfiniteTimeSpan);
                return state;
            }
            start = time.GetTimestamp();
            state = new(state.Round + 1, time.GetUtcNow().Add(period).ToUnixTimeMilliseconds(), true, "更新中");
            wake ??= time.CreateTimer(_ => Request(false), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            wake.Change(period, Timeout.InfiniteTimeSpan);
            Changed?.Invoke(state);
            active = Task.Run(() =>
            {
                string status;
                try { status = (manual ? manualCollect??collect : collect)(stop.Token); }
                catch (OperationCanceledException) { status = "已取消"; }
                catch { status = "本轮失败"; }
                lock (gate)
                {
                    if (time.GetElapsedTime(start) >= period)
                    {
                        var left = period - TimeSpan.FromTicks(time.GetElapsedTime(start).Ticks % period.Ticks);
                        state = state with { Deadline = time.GetUtcNow().Add(left).ToUnixTimeMilliseconds() };
                        wake.Change(left, Timeout.InfiniteTimeSpan);
                    }
                    state = state with { Busy = false, Status = status };
                    Changed?.Invoke(state);
                }
            });
            return state;
        }
    }
    public async ValueTask DisposeAsync()
    {
        lock (gate) stop.Cancel();
        await Completion;
        wake?.Dispose();
        stop.Dispose();
    }
}
