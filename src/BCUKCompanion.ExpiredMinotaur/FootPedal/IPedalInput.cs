namespace BCUKCompanion.ExpiredMinotaur.FootPedal;

/// <summary>A key going down or up on one keyboard-like device.</summary>
/// <param name="DeviceId">The device's id, as <see cref="DevicePath.ToId"/> writes it.</param>
/// <param name="Key">The Windows virtual-key code.</param>
/// <param name="IsDown">True for a press (auto-repeats included), false for a release.</param>
internal readonly record struct KeyChange(string DeviceId, int Key, bool IsDown);

/// <summary>Reports the keys pressed on every keyboard-like device, whichever app has focus.</summary>
internal interface IPedalInput : IDisposable
{
    /// <summary>Raised for each key change.</summary>
    event Action<KeyChange>? KeyChanged;

    /// <summary>Raised when a keyboard-like device is plugged in or removed.</summary>
    event Action? DevicesChanged;
}
