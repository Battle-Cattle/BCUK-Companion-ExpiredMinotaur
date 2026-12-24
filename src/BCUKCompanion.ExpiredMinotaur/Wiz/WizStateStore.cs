using System.Collections.Concurrent;

namespace BCUKCompanion.ExpiredMinotaur.Wiz;

/// <summary>
/// The states saved by "Save state" actions, per device and slot. Kept in memory only, so a state from days ago is
/// never restored after a restart. A state belongs to the device entry and the bulb it points at, told apart by MAC
/// address, or by IP address while that isn't known. So one read from an edited, unsaved address isn't sent to the saved one.
/// </summary>
internal sealed class WizStateStore
{
    /// <summary>Each slot's newest save: its ticket, the device as it was read, and the state once it has been read.</summary>
    private readonly ConcurrentDictionary<(Guid DeviceId, string Slot), (long Ticket, WizDevice Source, WizPilotStatus? Status)> states = new();

    /// <summary>The last ticket handed out.</summary>
    private long lastTicket;

    /// <summary>Starts a save: empties the slot, so a save that fails can't leave an older state to be restored.</summary>
    /// <param name="device">The device about to be read.</param>
    /// <param name="slot">The slot's name, matched without regard to case; empty for the device's default slot.</param>
    /// <returns>The ticket to pass to <see cref="Save"/>.</returns>
    public long Begin(WizDevice device, string slot)
    {
        var ticket = Interlocked.Increment(ref lastTicket);
        (long Ticket, WizDevice Source, WizPilotStatus? Status) started = (ticket, device, null);
        states.AddOrUpdate(Key(device, slot), started, (_, newest) => ticket > newest.Ticket ? started : newest);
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
            states.TryUpdate(key, newest with { Status = status }, newest);
        }
    }

    /// <summary>The state saved in a slot; it stays there, so it can be restored again.</summary>
    /// <param name="device">The device the slot belongs to, as it is now.</param>
    /// <param name="slot">The slot's name.</param>
    /// <returns>The state, or null when the newest save there read none, or read it from another bulb.</returns>
    public WizPilotStatus? Find(WizDevice device, string slot) =>
        states.TryGetValue(Key(device, slot), out var saved) && IsSameBulb(saved.Source, device) ? saved.Status : null;

    /// <summary>The dictionary key for a slot.</summary>
    /// <param name="device">The device the slot belongs to.</param>
    /// <param name="slot">The slot's name.</param>
    /// <returns>The device entry and the upper-cased slot name.</returns>
    private static (Guid DeviceId, string Slot) Key(WizDevice device, string slot) => (device.Id, slot.ToUpperInvariant());

    /// <summary>
    /// Whether two versions of a device entry point at the same bulb: by MAC address when both know it, and by IP
    /// address otherwise, so first learning the MAC address doesn't lose what was saved.
    /// </summary>
    /// <param name="source">The entry as it was when its state was read.</param>
    /// <param name="device">The entry as it is now.</param>
    /// <returns>Whether the state still belongs to the entry.</returns>
    private static bool IsSameBulb(WizDevice source, WizDevice device) =>
        source.MacAddress is { } was && device.MacAddress is { } now
            ? was.Equals(now, StringComparison.OrdinalIgnoreCase)
            : source.IpAddress.Equals(device.IpAddress, StringComparison.OrdinalIgnoreCase);
}
