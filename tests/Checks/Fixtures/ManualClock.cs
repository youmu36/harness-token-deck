sealed class ManualClock : TimeProvider
{
    DateTimeOffset current = DateTimeOffset.UnixEpoch;
    public override DateTimeOffset GetUtcNow() => current;
    public override long GetTimestamp() => current.UtcTicks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public void Step(double seconds) => current = current.AddMilliseconds(Math.Round(seconds * 1000));
    public void Set(string date) => current = DateTimeOffset.Parse(date);
}
