namespace BCUKCompanion.ExpiredMinotaur.FootPedal;

/// <summary>
/// Matches key changes to pedals and reports the gestures they make. Each physical unit is timed on its own,
/// so two pedals of the same model can't complete each other's gestures.
/// </summary>
internal sealed class PedalEngine
{
    private readonly List<(Pedal Pedal, Dictionary<nint, GestureRecognizer> Units)> pedals;
    private readonly int doubleTapMs;
    private readonly int holdMs;

    /// <summary>Watches a set of pedals.</summary>
    /// <param name="configured">The pedals.</param>
    /// <param name="doubleTapMs">The double tap time, in milliseconds.</param>
    /// <param name="holdMs">The hold time, in milliseconds.</param>
    public PedalEngine(IEnumerable<Pedal> configured, int doubleTapMs, int holdMs)
    {
        pedals = configured.Select(p => (p, new Dictionary<nint, GestureRecognizer>())).ToList();
        this.doubleTapMs = doubleTapMs;
        this.holdMs = holdMs;
    }

    /// <summary>Raised for each gesture that has actions to run.</summary>
    public event Action<Pedal, PedalGesture>? GestureDue;

    /// <summary>The soonest time <see cref="Tick"/> needs calling, in milliseconds, or null.</summary>
    public long? NextDeadline => pedals.SelectMany(p => p.Units.Values).Min(r => r.Deadline);

    /// <summary>Handles a key change. Only the pedal's own model counts; an unidentified device never does.</summary>
    /// <param name="change">The key change.</param>
    /// <param name="now">The current time in milliseconds.</param>
    public void OnKey(KeyChange change, long now)
    {
        if (change.DeviceId.Length == 0)
        {
            return;
        }

        foreach (var (pedal, units) in pedals.Where(p => Matches(p.Pedal, change)))
        {
            var recognizer = RecognizerFor(pedal, units, change.Source);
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
        foreach (var (pedal, units) in pedals)
        {
            foreach (var recognizer in units.Values)
            {
                if (recognizer.Tick(now) is { } gesture)
                {
                    Raise(pedal, gesture);
                }
            }
        }
    }

    /// <summary>Forgets an unplugged device's press in progress, since it never sends its release.</summary>
    /// <param name="source">The device that went.</param>
    public void Remove(nint source) => pedals.ForEach(p => p.Units.Remove(source));

    /// <summary>Whether a key change is from the pedal's model and key.</summary>
    /// <param name="pedal">The pedal.</param>
    /// <param name="change">The key change.</param>
    /// <returns>True when both match.</returns>
    private static bool Matches(Pedal pedal, KeyChange change) =>
        pedal.Key == change.Key && string.Equals(pedal.DeviceId, change.DeviceId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Finds or starts the timing for one physical unit of a pedal.</summary>
    /// <param name="pedal">The pedal.</param>
    /// <param name="units">The pedal's timing so far.</param>
    /// <param name="source">The unit.</param>
    /// <returns>The unit's recognizer.</returns>
    private GestureRecognizer RecognizerFor(Pedal pedal, Dictionary<nint, GestureRecognizer> units, nint source)
    {
        if (!units.TryGetValue(source, out var recognizer))
        {
            units[source] = recognizer = new GestureRecognizer(pedal.DoubleTap.Count > 0, pedal.Hold.Count > 0, doubleTapMs, holdMs);
        }

        return recognizer;
    }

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
