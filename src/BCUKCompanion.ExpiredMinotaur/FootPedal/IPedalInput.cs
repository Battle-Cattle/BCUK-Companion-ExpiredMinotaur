namespace BCUKCompanion.ExpiredMinotaur.FootPedal;

/// <summary>A key going down or up on one keyboard-like device.</summary>
/// <param name="DeviceId">The device's id, as <see cref="DevicePath.ToId"/> writes it.</param>
/// <param name="Key">The Windows virtual-key code.</param>
/// <param name="IsDown">True for a press (auto-repeats included), false for a release.</param>
/// <param name="Source">Which physical device it was, for as long as it stays plugged in.</param>
internal readonly record struct KeyChange(string DeviceId, int Key, bool IsDown, nint Source = 0);

/// <summary>Reports the keys pressed on every keyboard-like device, whichever app has focus.</summary>
internal interface IPedalInput : IDisposable
{
    /// <summary>Raised for each key change.</summary>
    event Action<KeyChange>? KeyChanged;

    /// <summary>Raised with the <see cref="KeyChange.Source"/> of a keyboard-like device that was unplugged.</summary>
    event Action<nint>? DeviceRemoved;
}
