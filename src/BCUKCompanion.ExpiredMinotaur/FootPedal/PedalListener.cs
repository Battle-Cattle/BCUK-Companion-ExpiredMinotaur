using BCUKCompanion.Core.Actions;

namespace BCUKCompanion.ExpiredMinotaur.FootPedal;

/// <summary>Feeds key changes to a <see cref="PedalEngine"/>, times its gestures and runs their actions.</summary>
internal sealed class PedalListener : IDisposable
{
    private readonly Lock gate = new();
    private readonly IPedalInput input;
    private readonly PedalEngine engine;
    private readonly TimeProvider timeProvider;
    private readonly ITimer timer;
    private readonly long started;
    private bool disposed;

    /// <summary>Starts listening.</summary>
    /// <param name="input">Reports the keys; disposed with the listener.</param>
    /// <param name="config">The pedals and press times.</param>
    /// <param name="run">Runs a gesture's actions, reporting failures under the given name.</param>
    /// <param name="timeProvider">Times the gestures.</param>
    public PedalListener(
        IPedalInput input, ActionsConfig config, Func<string, IReadOnlyList<IEventAction>, Task> run, TimeProvider timeProvider)
    {
        this.input = input;
        this.timeProvider = timeProvider;
        started = timeProvider.GetTimestamp();
        engine = new PedalEngine(config.Pedals.OfType<Pedal>(), config.PedalDoubleTapMs, config.PedalHoldMs);
        // The runner reports its own failures and its task doesn't fault for them, so nothing waits on it.
        engine.GestureDue += (pedal, gesture) => _ = run($"{pedal.Name} ({Describe(gesture)})", pedal.ActionsFor(gesture));
        timer = timeProvider.CreateTimer(_ => OnTimer(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        input.KeyChanged += OnKeyChanged;
        input.DeviceRemoved += OnDeviceRemoved;
    }

    /// <summary>Milliseconds since the listener started.</summary>
    private long Now => (long)timeProvider.GetElapsedTime(started).TotalMilliseconds;

    /// <summary>Stops listening.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            timer.Dispose();
        }

        input.KeyChanged -= OnKeyChanged;
        input.DeviceRemoved -= OnDeviceRemoved;
        input.Dispose();
    }

    /// <summary>The words for a gesture.</summary>
    /// <param name="gesture">The gesture.</param>
    /// <returns>E.g. "double tap".</returns>
    private static string Describe(PedalGesture gesture) => gesture switch
    {
        PedalGesture.Tap => "tap",
        PedalGesture.DoubleTap => "double tap",
        _ => "hold",
    };

    /// <summary>Handles a key change.</summary>
    /// <param name="change">The key change.</param>
    private void OnKeyChanged(KeyChange change) => Apply(() => engine.OnKey(change, Now));

    /// <summary>Drops an unplugged device's press in progress: it never sends its release.</summary>
    /// <param name="source">The device that went.</param>
    private void OnDeviceRemoved(nint source) => Apply(() => engine.Remove(source));

    /// <summary>Fires whatever has come due.</summary>
    private void OnTimer() => Apply(() => engine.Tick(Now));

    /// <summary>Changes the engine, then sets the timer for its next deadline. Keys and the timer arrive on different threads.</summary>
    /// <param name="change">The change.</param>
    private void Apply(Action change)
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            change();
            var wait = engine.NextDeadline is { } due
                ? TimeSpan.FromMilliseconds(Math.Max(due - Now, 1))
                : Timeout.InfiniteTimeSpan;
            timer.Change(wait, Timeout.InfiniteTimeSpan);
        }
    }
}
