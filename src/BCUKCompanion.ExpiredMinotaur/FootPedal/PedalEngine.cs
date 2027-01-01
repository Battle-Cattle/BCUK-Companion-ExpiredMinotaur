namespace BCUKCompanion.ExpiredMinotaur.FootPedal;

/// <summary>Matches key changes to pedals and reports the gestures they make.</summary>
internal sealed class PedalEngine
{
    private readonly List<(Pedal Pedal, GestureRecognizer Recognizer)> pedals;

    /// <summary>Watches a set of pedals.</summary>
    /// <param name="configured">The pedals.</param>
    /// <param name="doubleTapMs">The double tap time, in milliseconds.</param>
    /// <param name="holdMs">The hold time, in milliseconds.</param>
    public PedalEngine(IEnumerable<Pedal> configured, int doubleTapMs, int holdMs) =>
        pedals = configured
            .Select(p => (p, new GestureRecognizer(p.DoubleTap.Count > 0, p.Hold.Count > 0, doubleTapMs, holdMs)))
            .ToList();

    /// <summary>Raised for each gesture that has actions to run.</summary>
    public event Action<Pedal, PedalGesture>? GestureDue;

    /// <summary>The soonest time <see cref="Tick"/> needs calling, in milliseconds, or null.</summary>
    public long? NextDeadline => pedals.Min(p => p.Recognizer.Deadline);

    /// <summary>Handles a key change. Only the pedal's own device counts, not the same key elsewhere.</summary>
    /// <param name="change">The key change.</param>
    /// <param name="now">The current time in milliseconds.</param>
    public void OnKey(KeyChange change, long now)
    {
        foreach (var (pedal, recognizer) in pedals)
        {
            if (pedal.Key != change.Key || !string.Equals(pedal.DeviceId, change.DeviceId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (change.IsDown)
            {
                foreach (var gesture in recognizer.Down(now))
                {
                    Raise(pedal, gesture);
                }
            }
            else if (recognizer.Up(now) is { } gesture)
            {
                Raise(pedal, gesture);
            }
        }
    }

    /// <summary>Fires whatever has come due on any pedal.</summary>
    /// <param name="now">The current time in milliseconds.</param>
    public void Tick(long now)
    {
        foreach (var (pedal, recognizer) in pedals)
        {
            if (recognizer.Tick(now) is { } gesture)
            {
                Raise(pedal, gesture);
            }
        }
    }

    /// <summary>Forgets presses in progress, since an unplugged pedal never sends its release.</summary>
    public void Reset() => pedals.ForEach(p => p.Recognizer.Reset());

    /// <summary>Reports a gesture that has something assigned to it.</summary>
    /// <param name="pedal">The pedal.</param>
    /// <param name="gesture">How it was pressed.</param>
    private void Raise(Pedal pedal, PedalGesture gesture)
    {
        if (pedal.ActionsFor(gesture).Count > 0)
        {
            GestureDue?.Invoke(pedal, gesture);
        }
    }
}
