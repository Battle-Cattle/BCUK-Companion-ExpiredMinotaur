using System.Collections.Concurrent;

namespace BCUKCompanion.ExpiredMinotaur.Wiz;

/// <summary>
/// The states saved by "Save state" actions, per device and slot. Kept in memory only, so a state from days ago is
/// never restored after a restart. A state belongs to the device entry and the bulb it points at: its MAC address, or
/// its IP address while that isn't known. So one read from an edited, unsaved address isn't sent to the saved one.
/// </summary>
internal sealed class WizStateStore
{
    /// <summary>Each slot's newest save: its ticket, and the state once it has been read.</summary>
    private readonly ConcurrentDictionary<(Guid DeviceId, string Address, string Slot), (long Ticket, WizPilotStatus? Status)> states = new();

    /// <summary>The last ticket handed out.</summary>
    private long lastTicket;

    /// <summary>Starts a save: empties the slot, so a save that fails can't leave an older state to be restored.</summary>
    /// <param name="device">The device about to be read.</param>
    /// <param name="slot">The slot's name, matched without regard to case; empty for the device's default slot.</param>
    /// <returns>The ticket to pass to <see cref="Save"/>.</returns>
    public long Begin(WizDevice device, string slot)
    {
        var ticket = Interlocked.Increment(ref lastTicket);
        states.AddOrUpdate(Key(device, slot), (ticket, null), (_, newest) => ticket > newest.Ticket ? (ticket, null) : newest);
        return ticket;
    }

    /// <summary>Keeps the state a save read, unless a newer save has started in the slot since.</summary>
    /// <param name="device">The device passed to <see cref="Begin"/>.</param>
    /// <param name="slot">The slot's name.</param>
    /// <param name="ticket">What <see cref="Begin"/> returned for this save.</param>
    /// <param name="status">The state to keep.</param>
    public void Save(WizDevice device, string slot, long ticket, WizPilotStatus status)
    {
        var key = Key(device, slot);
        if (states.TryGetValue(key, out var newest) && newest.Ticket == ticket)
        {
            states.TryUpdate(key, (ticket, status), newest);
        }
    }

    /// <summary>The state saved in a slot; it stays there, so it can be restored again.</summary>
    /// <param name="device">The device the slot belongs to.</param>
    /// <param name="slot">The slot's name.</param>
    /// <returns>The state, or null when the newest save there hasn't read one.</returns>
    public WizPilotStatus? Find(WizDevice device, string slot) => states.GetValueOrDefault(Key(device, slot)).Status;

    /// <summary>The dictionary key for a slot.</summary>
    /// <param name="device">The device the slot belongs to.</param>
    /// <param name="slot">The slot's name.</param>
    /// <returns>The device entry, its MAC address (or IP address without one) and the slot name, upper-cased.</returns>
    private static (Guid DeviceId, string Address, string Slot) Key(WizDevice device, string slot) =>
        (device.Id, (device.MacAddress ?? device.IpAddress).ToUpperInvariant(), slot.ToUpperInvariant());
}
