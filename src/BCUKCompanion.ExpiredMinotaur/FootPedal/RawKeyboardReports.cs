namespace BCUKCompanion.ExpiredMinotaur.FootPedal;

/// <summary>Turns Raw Input's keyboard reports into key changes, remembering which model each device is.</summary>
/// <param name="readPath">Reads a device's path; empty when Windows can't say.</param>
internal sealed class RawKeyboardReports(Func<nint, string> readPath)
{
    private const uint KeyboardType = 1;
    private const int KeyIsUp = 1;
    private const int Removal = 2;

    private readonly Dictionary<nint, string> ids = [];

    /// <summary>Reads one report.</summary>
    /// <param name="type">The kind of input the report holds.</param>
    /// <param name="key">The virtual-key code; 255 is filler in multi-part key sequences.</param>
    /// <param name="flags">The key flags.</param>
    /// <param name="device">The device's handle; zero when another program typed the key.</param>
    /// <returns>The key change, or null when it isn't a real key from an identified device.</returns>
    public KeyChange? Read(uint type, ushort key, ushort flags, nint device)
    {
        if (type != KeyboardType || key == 255 || device == 0)
        {
            return null;
        }

        return IdOf(device) is { } id ? new KeyChange(id, key, (flags & KeyIsUp) == 0, device) : null;
    }

    /// <summary>
    /// Handles a device arriving or leaving. Windows reuses handles, so what was remembered for that one is
    /// dropped. Others are kept: re-reading a held pedal's path could fail and lose its release.
    /// </summary>
    /// <param name="change">What happened, as <c>WM_INPUT_DEVICE_CHANGE</c> says it.</param>
    /// <param name="device">The handle of the device that changed.</param>
    /// <returns>True when a device was removed.</returns>
    public bool DeviceChanged(nint change, nint device)
    {
        ids.Remove(device);
        return change == Removal;
    }

    /// <summary>A device's id. A failed read isn't remembered, so the next key tries again.</summary>
    /// <param name="device">The device's handle.</param>
    /// <returns>The id, or null when the path can't be read.</returns>
    private string? IdOf(nint device)
    {
        if (ids.TryGetValue(device, out var known))
        {
            return known;
        }

        var path = readPath(device);
        return path.Length == 0 ? null : ids[device] = DevicePath.ToId(path);
    }
}
