using BCUKCompanion.ExpiredMinotaur.FootPedal;

namespace BCUKCompanion.ExpiredMinotaur.Tests.FootPedal;

/// <summary>Keyboards a test types on and unplugs.</summary>
internal sealed class FakeInput : IPedalInput
{
    public event Action<KeyChange>? KeyChanged;

    public event Action<nint>? DeviceRemoved;

    public bool Disposed { get; private set; }

    public void Press(KeyChange change) => KeyChanged?.Invoke(change);

    public void Remove(nint source) => DeviceRemoved?.Invoke(source);

    public void Dispose() => Disposed = true;
}
