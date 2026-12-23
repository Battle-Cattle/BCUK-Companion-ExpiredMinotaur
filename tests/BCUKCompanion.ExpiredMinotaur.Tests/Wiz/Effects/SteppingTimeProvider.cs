namespace BCUKCompanion.ExpiredMinotaur.Tests.Wiz.Effects;

/// <summary>A clock that only moves when something waits on it, and then by exactly that wait plus any lag.</summary>
internal sealed class SteppingTimeProvider : TimeProvider
{
    private long ticks;

    /// <summary>Every wait asked for, in order.</summary>
    public List<TimeSpan> Waits { get; } = [];

    /// <summary>Extra time that passes during the wait with the given 1-based number.</summary>
    public Func<int, TimeSpan> Lag { get; set; } = _ => TimeSpan.Zero;

    /// <summary>Returns false for a wait that should never end.</summary>
    public Func<int, bool> Fires { get; set; } = _ => true;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Read(ref ticks);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        int number;
        lock (Waits)
        {
            Waits.Add(dueTime);
            number = Waits.Count;
        }

        Interlocked.Add(ref ticks, (dueTime + Lag(number)).Ticks);
        if (Fires(number))
        {
            ThreadPool.QueueUserWorkItem(_ => callback(state));
        }

        return new NoTimer();
    }

    private sealed class NoTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
