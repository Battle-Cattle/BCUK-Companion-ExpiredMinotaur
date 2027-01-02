namespace BCUKCompanion.ExpiredMinotaur.FootPedal;

/// <summary>
/// Learns a pedal's device and key from the next key pressed and released. It waits for the release so that
/// nothing is still held when the pedals start listening again.
/// </summary>
internal sealed class PedalDetection : IDisposable
{
    private readonly IPedalInput input;
    private readonly Action<KeyChange> detected;
    private readonly Action ended;
    private readonly HashSet<(nint Source, int Key)> pressed = [];
    private bool done;
    private bool disposed;

    /// <summary>Starts waiting for a key.</summary>
    /// <param name="input">Reports the keys; disposed with the detection.</param>
    /// <param name="detected">Called once, with the release of the first key pressed since now.</param>
    /// <param name="ended">Called when the detection is disposed.</param>
    public PedalDetection(IPedalInput input, Action<KeyChange> detected, Action ended)
    {
        this.input = input;
        this.detected = detected;
        this.ended = ended;
        input.KeyChanged += OnKeyChanged;
        input.DeviceRemoved += OnDeviceRemoved;
    }

    /// <summary>Stops waiting. Don't call it from inside <c>detected</c>, which the input is still raising.</summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        input.KeyChanged -= OnKeyChanged;
        input.DeviceRemoved -= OnDeviceRemoved;
        input.Dispose();
        ended();
    }

    /// <summary>Forgets an unplugged device's presses: its source can be reused by another device.</summary>
    /// <param name="source">The device that went.</param>
    private void OnDeviceRemoved(nint source) => pressed.RemoveWhere(k => k.Source == source);

    /// <summary>Reports the first release of a key that also went down while waiting.</summary>
    /// <param name="change">The key change.</param>
    private void OnKeyChanged(KeyChange change)
    {
        var key = (change.Source, change.Key);
        if (done || change.DeviceId.Length == 0)
        {
            return;
        }

        if (change.IsDown)
        {
            pressed.Add(key);
        }
        else if (pressed.Contains(key))
        {
            done = true;
            detected(change);
        }
    }
}
