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

    /// <summary>Creates a relocator that discovers with <paramref name="discover"/> and saves to <paramref name="store"/>.</summary>
    /// <param name="discover">Runs discovery for the given window, yielding each device that answers (normally <see cref="WizClient.DiscoverAsync"/>).</param>
    /// <param name="store">Where the device list is saved.</param>
    public WizDeviceRelocator(
        Func<TimeSpan, CancellationToken, IAsyncEnumerable<WizDiscoveredDevice>> discover, ActionsConfigStore store)
    {
        this.discover = discover;
        this.store = store;
    }

    // Addresses a device was found to have left but that are still in the config, for the life of the app.
    // Each value numbers the marking, so a search only clears the mark that was there when it started.
    private readonly ConcurrentDictionary<(Guid Id, string Ip, string? Mac), long> stale = new();
    private long markings;

    /// <summary>Runs just after <see cref="IsStale"/> reads the mark, so a test can act before the caller does.</summary>
    internal Action? AfterStaleRead { get; set; }

    /// <summary>
    /// Whether the device has been found somewhere other than this address, which the list may still show.
    /// Another device may hold it by now, so search again before sending there.
    /// </summary>
    /// <param name="device">The device as listed.</param>
    /// <returns>True until the device is found back at this address; false for a record with another address or MAC.</returns>
    public bool IsStale(WizDevice device)
    {
        var marked = stale.ContainsKey(Binding(device));
        AfterStaleRead?.Invoke();
        return marked;
    }

    /// <summary>Looks for <paramref name="device"/> at a new address, by its MAC address.</summary>
    /// <param name="device">The device that didn't answer at its saved address.</param>
    /// <param name="cancellationToken">Ends the search early.</param>
    /// <returns>
    /// A task whose result is the device at its new address, or null when it has no MAC address, wasn't
    /// found, or answered from the address it already had. The new address is normally saved and
    /// reported through <see cref="Relocated"/>; it is neither when the saved record changed or was removed meanwhile
    /// or another entry has that address, and not saved if the file can't be written.
    /// </returns>
    public async Task<WizDevice?> RelocateAsync(WizDevice device, CancellationToken cancellationToken) =>
        await LocateAsync(device, cancellationToken).ConfigureAwait(false) is { } found && found.IpAddress != device.IpAddress
            ? found
            : null;

    /// <summary>
    /// Searches like <see cref="RelocateAsync"/>, but also says when the device answered from the address
    /// it already had, so a caller can tell that from not finding it.
    /// </summary>
    /// <param name="device">The device to look for.</param>
    /// <param name="cancellationToken">Ends the search early.</param>
    /// <returns>A task whose result is the device where this search found it, or null when it has no MAC address or wasn't found.</returns>
    internal async Task<WizDevice?> LocateAsync(WizDevice device, CancellationToken cancellationToken)
    {
        var wasMarked = stale.TryGetValue(Binding(device), out var marking);
        if (device.MacAddress is not { } mac
            || await FindAsync(mac, cancellationToken).ConfigureAwait(false) is not { } address)
        {
            return null;
        }

        if (address == device.IpAddress)
        {
            // Another search may have marked it again since this one started; that newer mark stays.
            if (wasMarked)
            {
                stale.TryRemove(KeyValuePair.Create(Binding(device), marking));
            }

            return device;
        }

        var moved = device with { IpAddress = address };
        if (Save(device, moved))
        {
            // Not raised when the move was refused: an open window must not adopt (and save) this move.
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
    /// <returns>False when the move was refused (nothing written); otherwise true, even if the write failed.</returns>
    private bool Save(WizDevice searched, WizDevice moved)
    {
        // The device has left this address, whether or not the write works. Marked before writing, under a new
        // number, so a search that started earlier can't clear the mark at any point after this.
        stale[Binding(searched)] = Interlocked.Increment(ref markings);
        var allowed = true;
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
            Debug.WriteLine($"Couldn't save Wiz device '{moved.Name}' at its new address {moved.IpAddress}: {ex.Message}");
        }

        return allowed;
    }

    /// <summary>The parts of a record that say where to reach its device.</summary>
    /// <param name="device">The record.</param>
    /// <returns>Its id, address and MAC, the MAC written one way.</returns>
    private static (Guid Id, string Ip, string? Mac) Binding(WizDevice device) =>
        (device.Id, device.IpAddress, WizDeviceList.NormalizeMac(device.MacAddress)?.ToUpperInvariant());

    /// <summary>Whether a saved record still has the address and MAC a search was made for.</summary>
    /// <param name="saved">The record as saved now.</param>
    /// <param name="searched">The device as it was when the search started.</param>
    /// <returns>True when the address and MAC are both unchanged.</returns>
    private static bool StillBoundTo(WizDevice saved, WizDevice searched) =>
        string.Equals(saved.IpAddress, searched.IpAddress, StringComparison.OrdinalIgnoreCase)
        && WizDeviceList.SameMac(saved.MacAddress, searched.MacAddress);
}
