using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;

namespace BCUKCompanion.ExpiredMinotaur.Wiz;

/// <summary>A WiZ device found again at a new IP address.</summary>
/// <param name="DeviceId">The saved device's <see cref="WizDevice.Id"/>.</param>
/// <param name="OldIpAddress">The address it no longer answered at.</param>
/// <param name="NewIpAddress">The address it answered from, now saved.</param>
public sealed record WizDeviceRelocated(Guid DeviceId, string OldIpAddress, string NewIpAddress);

/// <summary>
/// Finds a WiZ device again after its IP address changed (a new DHCP lease, a router reboot):
/// runs a short discovery, looks for the device's MAC address, and saves the new address to
/// actions-config.json so later actions go straight there.
/// </summary>
public sealed class WizDeviceRelocator
{
    /// <summary>How long to listen for the device; short, since an action is waiting on it.</summary>
    internal static readonly TimeSpan SearchWindow = TimeSpan.FromSeconds(2);

    private readonly Func<TimeSpan, CancellationToken, IAsyncEnumerable<WizDiscoveredDevice>> discover;
    private readonly ActionsConfigStore store;

    /// <summary>
    /// Raised after a device is found at a new address and saved, on whichever thread ran the
    /// action, so an open Actions window can show (and keep) the new address.
    /// </summary>
    public event EventHandler<WizDeviceRelocated>? Relocated;

    // Moves found but not saved, by device id. Kept for the life of the app.
    private readonly ConcurrentDictionary<Guid, UnsavedMove> unsaved = new();

    /// <summary>A found address that isn't in the config file.</summary>
    /// <param name="Saved">The record that was searched for, as the file has it.</param>
    /// <param name="FoundAddress">The address it answered from.</param>
    private sealed record UnsavedMove(WizDevice Saved, string FoundAddress);

    /// <summary>What became of saving a found address.</summary>
    private enum SaveResult
    {
        /// <summary>The file has the address.</summary>
        Written,

        /// <summary>The record or another entry rules the address out.</summary>
        Refused,

        /// <summary>The file couldn't be written.</summary>
        Failed,
    }

    /// <summary>Creates a relocator that discovers with <paramref name="discover"/> and saves to <paramref name="store"/>.</summary>
    /// <param name="discover">Runs discovery for the given window, yielding each device that answers (normally <see cref="WizClient.DiscoverAsync"/>).</param>
    /// <param name="store">Where the device list is saved.</param>
    public WizDeviceRelocator(
        Func<TimeSpan, CancellationToken, IAsyncEnumerable<WizDiscoveredDevice>> discover, ActionsConfigStore store)
    {
        this.discover = discover;
        this.store = store;
    }

    /// <summary>
    /// A saved device at the address it was last found at, when that address couldn't be saved. Without
    /// this, a later event would trust the saved address again, which another device may now hold.
    /// </summary>
    /// <param name="saved">The device as saved.</param>
    /// <returns>
    /// The device at the found address while its saved address and MAC are still the ones searched for;
    /// otherwise <paramref name="saved"/>.
    /// </returns>
    public WizDevice Current(WizDevice saved) =>
        unsaved.TryGetValue(saved.Id, out var move) && StillBoundTo(saved, move.Saved)
            ? saved with { IpAddress = move.FoundAddress }
            : saved;

    /// <summary>Looks for <paramref name="device"/> at a new address, by its MAC address.</summary>
    /// <param name="device">The device that didn't answer at its saved address.</param>
    /// <param name="cancellationToken">Ends the search early.</param>
    /// <returns>
    /// A task whose result is the device at its new address, or null when it has no MAC address, wasn't
    /// found, or answered from the address it already had. An address that isn't saved is remembered (see
    /// <see cref="Current"/>). The new address is normally saved and
    /// reported through <see cref="Relocated"/>; it is neither when the saved record changed or was removed meanwhile
    /// or another entry has that address, and not saved if the file can't be written.
    /// </returns>
    public async Task<WizDevice?> RelocateAsync(WizDevice device, CancellationToken cancellationToken)
    {
        if (device.MacAddress is not { } mac
            || await FindAsync(mac, cancellationToken).ConfigureAwait(false) is not { } address
            || address == device.IpAddress)
        {
            return null;
        }

        // The caller may hold an unsaved address (see Current); the file still has the recorded one.
        var recorded = unsaved.TryGetValue(device.Id, out var move) && move.FoundAddress == device.IpAddress ? move.Saved : device;
        var moved = device with { IpAddress = address };
        var result = address == recorded.IpAddress ? SaveResult.Written : Save(recorded, moved);
        if (result == SaveResult.Written)
        {
            unsaved.TryRemove(device.Id, out _);
        }
        else
        {
            unsaved[device.Id] = new UnsavedMove(recorded, address);
        }

        // Not raised when the move was refused: an open window must not adopt (and save) this move.
        if (result != SaveResult.Refused)
        {
            Relocated?.Invoke(this, new WizDeviceRelocated(device.Id, device.IpAddress, address));
        }

        return moved;
    }

    /// <summary>Runs discovery until a device with <paramref name="mac"/> answers.</summary>
    /// <param name="mac">The MAC address to look for.</param>
    /// <param name="cancellationToken">Ends the search early.</param>
    /// <returns>A task whose result is the address it answered from, or null when it didn't answer within <see cref="SearchWindow"/>.</returns>
    private async Task<string?> FindAsync(string mac, CancellationToken cancellationToken)
    {
        await foreach (var found in discover(SearchWindow, cancellationToken).WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (WizDeviceList.SameMac(found.MacAddress, mac))
            {
                return found.IpAddress;
            }
        }

        return null;
    }

    /// <summary>
    /// Saves <paramref name="moved"/>'s new address, best-effort: the action uses it either way. Only
    /// writes if the saved record still has the address and MAC that were searched for, so an edit
    /// saved while the search ran is never overwritten, and no other record has the new address.
    /// </summary>
    /// <param name="searched">The device as it was when the search started.</param>
    /// <param name="moved">The device at its new address.</param>
    /// <returns>Whether the address was written, refused, or allowed but not writable.</returns>
    private SaveResult Save(WizDevice searched, WizDevice moved)
    {
        var allowed = true;
        var failed = false;
        try
        {
            store.Update(config =>
            {
                var index = config.Devices.FindIndex(d => d.Id == moved.Id);
                if (index < 0)
                {
                    allowed = false;
                    return false;
                }

                allowed = StillBoundTo(config.Devices[index], searched)
                    && !WizDeviceList.IsDuplicateIp(config.Devices, moved.IpAddress, exceptId: moved.Id);
                if (allowed)
                {
                    config.Devices[index] = config.Devices[index] with { IpAddress = moved.IpAddress };
                }

                return allowed;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failed = true;
            Debug.WriteLine($"Couldn't save Wiz device '{moved.Name}' at its new address {moved.IpAddress}: {ex.Message}");
        }

        if (!allowed)
        {
            return SaveResult.Refused;
        }

        return failed ? SaveResult.Failed : SaveResult.Written;
    }

    /// <summary>Whether a saved record still has the address and MAC a search was made for.</summary>
    /// <param name="saved">The record as saved now.</param>
    /// <param name="searched">The device as it was when the search started.</param>
    /// <returns>True when the address and MAC are both unchanged.</returns>
    private static bool StillBoundTo(WizDevice saved, WizDevice searched) =>
        string.Equals(saved.IpAddress, searched.IpAddress, StringComparison.OrdinalIgnoreCase)
        && WizDeviceList.SameMac(saved.MacAddress, searched.MacAddress);
}
