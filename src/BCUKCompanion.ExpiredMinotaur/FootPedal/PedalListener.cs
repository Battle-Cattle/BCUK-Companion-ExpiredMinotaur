using BCUKCompanion.Core.Actions;

namespace BCUKCompanion.ExpiredMinotaur.FootPedal;

/// <summary>Feeds key changes to a <see cref="PedalEngine"/>, times its gestures and runs their actions.</summary>
internal sealed class PedalListener : IDisposable
{
    private readonly Lock gate = new();
    private readonly IPedalInput input;
    private readonly Func<string, IReadOnlyList<IEventAction>, Task> run;
    private readonly TimeProvider timeProvider;
    private readonly ITimer timer;
    private readonly long started;
    private readonly HashSet<(nint Source, int Key)> held = [];
    private readonly HashSet<(nint Source, int Key)> ignoredUntilReleased = [];
    private PedalEngine engine;
    private ActionsConfig config;
    private LentInput? lent;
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
        this.run = run;
        started = timeProvider.GetTimestamp();
        this.config = config;
        engine = CreateEngine(config);
        timer = timeProvider.CreateTimer(_ => OnTimer(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        input.KeyChanged += OnKeyChanged;
        input.DeviceRemoved += OnDeviceRemoved;
    }

    /// <summary>Milliseconds since the listener started.</summary>
    private long Now => (long)timeProvider.GetElapsedTime(started).TotalMilliseconds;

    /// <summary>
    /// Swaps in saved pedals without registering for input again. Presses in progress are dropped, and a key
    /// still down is ignored until it is released, so its auto-repeat can't count as a new press.
    /// </summary>
    /// <param name="saved">The pedals and press times.</param>
    public void Update(ActionsConfig saved) => Apply(() =>
    {
        config = saved;
        Restart();
    });

    /// <summary>
    /// Hands the keys to someone else, running no pedals until the returned input is disposed. It shares this
    /// registration, so nothing has to be registered again. Keys already down are left out until released.
    /// </summary>
    /// <returns>The keys pressed from now on.</returns>
    public IPedalInput Lend()
    {
        var borrowed = new LentInput(this);
        Apply(() =>
        {
            lent = borrowed;
            Restart();
        });
        return borrowed;
    }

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
    internal static string Describe(PedalGesture gesture) => gesture switch
    {
        PedalGesture.Tap => "tap",
        PedalGesture.DoubleTap => "double tap",
        _ => "hold",
    };

    /// <summary>Builds the engine for a config and runs the actions of its gestures.</summary>
    /// <param name="config">The pedals and press times.</param>
    /// <returns>The engine.</returns>
    private PedalEngine CreateEngine(ActionsConfig config)
    {
        var created = new PedalEngine(config.Pedals.OfType<Pedal>(), config.PedalDoubleTapMs, config.PedalHoldMs);
        // The runner reports its own failures and its task doesn't fault for them, so nothing waits on it.
        created.GestureDue += (pedal, gesture) => _ = run($"{pedal.Name} ({Describe(gesture)})", pedal.ActionsFor(gesture));
        return created;
    }

    /// <summary>Handles a key change, tracking which keys are down.</summary>
    /// <param name="change">The key change.</param>
    private void OnKeyChanged(KeyChange change) => Apply(() =>
    {
        var key = (change.Source, change.Key);
        if (change.IsDown)
        {
            held.Add(key);
        }
        else
        {
            held.Remove(key);
        }

        // The release of an ignored key ends the ignoring, and is ignored itself.
        var ignored = change.IsDown ? ignoredUntilReleased.Contains(key) : ignoredUntilReleased.Remove(key);
        if (ignored)
        {
            return;
        }

        if (lent is { } borrower)
        {
            borrower.Raise(change);
        }
        else
        {
            engine.OnKey(change, Now);
        }
    });

    /// <summary>Drops presses in progress, and ignores the keys still down until they're released.</summary>
    private void Restart()
    {
        engine = CreateEngine(config);
        ignoredUntilReleased.UnionWith(held);
    }

    /// <summary>Runs the pedals again once the keys are handed back.</summary>
    /// <param name="borrowed">The input being disposed; ignored if it was since replaced.</param>
    private void TakeBack(LentInput borrowed) => Apply(() =>
    {
        if (lent == borrowed)
        {
            lent = null;
            Restart();
        }
    });

    /// <summary>Drops an unplugged device's press in progress: it never sends its release.</summary>
    /// <param name="source">The device that went.</param>
    private void OnDeviceRemoved(nint source) => Apply(() =>
    {
        held.RemoveWhere(k => k.Source == source);
        ignoredUntilReleased.RemoveWhere(k => k.Source == source);
        engine.Remove(source);
        lent?.Remove(source);
    });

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

    /// <summary>The listener's keys, while someone else has them.</summary>
    /// <param name="owner">The listener to hand them back to.</param>
    private sealed class LentInput(PedalListener owner) : IPedalInput
    {
        /// <inheritdoc/>
        public event Action<KeyChange>? KeyChanged;

        /// <inheritdoc/>
        public event Action<nint>? DeviceRemoved;

        /// <summary>Passes a key change to the borrower.</summary>
        /// <param name="change">The key change.</param>
        public void Raise(KeyChange change) => KeyChanged?.Invoke(change);

        /// <summary>Tells the borrower a device went.</summary>
        /// <param name="source">The device that went.</param>
        public void Remove(nint source) => DeviceRemoved?.Invoke(source);

        /// <inheritdoc/>
        public void Dispose() => owner.TakeBack(this);
    }
}
