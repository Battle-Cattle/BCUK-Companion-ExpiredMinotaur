using System.Collections.Concurrent;

namespace BCUKCompanion.ExpiredMinotaur.Wiz;

/// <summary>
/// The states saved by "Save state" actions, per device and slot. Kept in memory only, so a state from days ago is
/// never restored after a restart.
/// </summary>
internal sealed class WizStateStore
{
    /// <summary>The saved states, by device and upper-cased slot name.</summary>
    private readonly ConcurrentDictionary<(Guid DeviceId, string Slot), WizPilotStatus> states = new();

    /// <summary>Keeps a device's state, replacing any already in the slot.</summary>
    /// <param name="deviceId">The device the state was read from.</param>
    /// <param name="slot">The slot's name, matched without regard to case; empty for the device's default slot.</param>
    /// <param name="status">The state to keep.</param>
    public void Save(Guid deviceId, string slot, WizPilotStatus status) => states[Key(deviceId, slot)] = status;

    /// <summary>Drops a slot's state, so a failed save can't leave an older one to be restored.</summary>
    /// <param name="deviceId">The device the slot belongs to.</param>
    /// <param name="slot">The slot's name.</param>
    public void Forget(Guid deviceId, string slot) => states.TryRemove(Key(deviceId, slot), out _);

    /// <summary>The state saved in a slot; it stays there, so it can be restored again.</summary>
    /// <param name="deviceId">The device the slot belongs to.</param>
    /// <param name="slot">The slot's name.</param>
    /// <returns>The state, or null when nothing has been saved there since the app started.</returns>
    public WizPilotStatus? Find(Guid deviceId, string slot) => states.GetValueOrDefault(Key(deviceId, slot));

    /// <summary>The dictionary key for a slot.</summary>
    /// <param name="deviceId">The device the slot belongs to.</param>
    /// <param name="slot">The slot's name.</param>
    /// <returns>The device and the upper-cased slot name.</returns>
    private static (Guid DeviceId, string Slot) Key(Guid deviceId, string slot) => (deviceId, slot.ToUpperInvariant());
}
