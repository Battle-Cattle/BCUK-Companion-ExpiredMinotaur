using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;

namespace BCUKCompanion.ExpiredMinotaur.Wiz;

/// <summary>A WiZ device found again at a new IP address.</summary>
/// <param name="DeviceId">The saved device's <see cref="WizDevice.Id"/>.</param>
/// <param name="OldIpAddress">The address it no longer answered at.</param>
/// <param name="NewIpAddress">The address it answered from.</param>
/// <param name="UnwrittenIpAddress">
/// An address reported earlier that couldn't be written to the file, which a listener may still hold; null when there is none.
/// </param>
public sealed record WizDeviceRelocated(Guid DeviceId, string OldIpAddress, string NewIpAddress, string? UnwrittenIpAddress = null);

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
    /// Raised after a device is found at a new address that wasn't refused (see <see cref="RelocateAsync"/>), or
    /// back at its saved one after a move that couldn't be written, on whichever thread ran the action, so an
    /// open Actions window can show (and keep) the address. Events arrive in the order the moves were saved, and
    /// the next save waits for the handlers, so a handler must only queue its work.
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

    // Held from a save until it's reported, so saves don't overlap and reports keep their order.
    private readonly Lock commit = new();

    // The last address reported for a device whose write failed, by device id.
    private readonly ConcurrentDictionary<Guid, string> unwritten = new();

    // Addresses a device was found to have left, for the life of the app.
    // Each value numbers the marking, so a search only clears a mark made before it started.
    private readonly ConcurrentDictionary<(Guid Id, string Ip, string? Mac), long> stale = new();
    private long markings;

    // How many moves from each address are queued or being saved; it stays stale until the last has finished.
    private readonly ConcurrentDictionary<(Guid Id, string Ip, string? Mac), int> moving = new();

    // Held to read a move count and a mark together, and to change either in a way that could split that read.
    private readonly Lock marks = new();

    /// <summary>Runs between the two reads <see cref="IsMarked"/> makes, so a test can try to act between them.</summary>
    internal Action? BetweenMarkReads { get; set; }

    /// <summary>Runs just after <see cref="IsStale"/> reads the mark, so a test can act before the caller does.</summary>
    internal Action? AfterStaleRead { get; set; }

    /// <summary>Runs after a save has marked the old address and before it writes, so a test can act in between.</summary>
    internal Action? BeforeWrite { get; set; }

    /// <summary>Runs as a return is about to be reported, so a test can act before the unwritten address is taken.</summary>
    internal Action? BeforeReturnTaken { get; set; }

    /// <summary>
    /// Whether the device has been found somewhere other than this address, which the list may still show.
    /// Another device may hold it by now, so search again before sending there.
    /// </summary>
    /// <param name="device">The device as listed.</param>
    /// <returns>True until the device is found back at this address; false for a record with another address or MAC.</returns>
    public bool IsStale(WizDevice device)
    {
        var marked = IsMarked(device);
        AfterStaleRead?.Invoke();
        return marked;
    }

    /// <summary>The check behind <see cref="IsStale"/>.</summary>
    /// <param name="device">The device as listed.</param>
    /// <returns>True while a move from this address is unfinished, or its mark hasn't been cleared.</returns>
    private bool IsMarked(WizDevice device)
    {
        var binding = Binding(device);
        using var held = marks.EnterScope();

        // Moves first: a save marks the address before it stops counting as one.
        if (moving.TryGetValue(binding, out var count) && count > 0)
        {
            return true;
        }

        BetweenMarkReads?.Invoke();
        return stale.ContainsKey(binding);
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
        var started = Interlocked.Read(ref markings);
        if (device.MacAddress is not { } mac
            || await FindAsync(mac, cancellationToken).ConfigureAwait(false) is not { } address)
        {
            return null;
        }

        var found = address == device.IpAddress ? device : device with { IpAddress = address };
        ClearMark(found, started);
        if (address == device.IpAddress)
        {
            ReportBack(device);
        }
        else
        {
            SaveAndReport(device, found);
        }

        return found;
    }

    /// <summary>
    /// Drops the mark on an address the device has just answered from. A mark made since the search
    /// started is newer news than the answer, and stays.
    /// </summary>
    /// <param name="found">The device where the search found it.</param>
    /// <param name="started">How many markings had been made when the search started.</param>
    private void ClearMark(WizDevice found, long started)
    {
        using var held = marks.EnterScope();
        if (stale.TryGetValue(Binding(found), out var marking) && marking <= started)
        {
            stale.TryRemove(KeyValuePair.Create(Binding(found), marking));
        }
    }

    /// <summary>Saves a move and reports it. A refused one is only reported if it's a return to the saved address.</summary>
    /// <param name="searched">The device as it was when the search started.</param>
    /// <param name="moved">The device at its new address.</param>
    private void SaveAndReport(WizDevice searched, WizDevice moved)
    {
        // Counted before waiting for the lock: the device has left this address however long the save is queued.
        var left = Binding(searched);
        using (marks.EnterScope())
        {
            moving.AddOrUpdate(left, 1, (_, count) => count + 1);
        }

        using var held = commit.EnterScope();
        SaveResult result;
        try
        {
            result = Save(searched, moved);
        }
        finally
        {
            moving.AddOrUpdate(left, 0, (_, count) => count - 1);
            moving.TryRemove(KeyValuePair.Create(left, 0));
        }

        // Not reported when the move was refused: an open window must not adopt (and save) this move.
        // It may still be a return: a search from an unwritten address that found the device at the saved one.
        if (result == SaveResult.Refused)
        {
            ReportIfSaved(moved);
            return;
        }

        unwritten.TryRemove(moved.Id, out var earlier);
        if (result == SaveResult.Failed)
        {
            unwritten[moved.Id] = moved.IpAddress;
        }

        Relocated?.Invoke(this, new WizDeviceRelocated(moved.Id, searched.IpAddress, moved.IpAddress, earlier));
    }

    /// <summary>
    /// Reports a device found at its saved address while a listener may hold one that couldn't be written.
    /// Waits for a move being saved, which may be newer news than this return.
    /// </summary>
    /// <param name="device">The device at the address that was searched from.</param>
    private void ReportBack(WizDevice device)
    {
        // Nothing unwritten means nothing to report, so an action needn't queue behind a save.
        if (!unwritten.ContainsKey(device.Id))
        {
            return;
        }

        using var held = commit.EnterScope();
        ReportIfSaved(device);
    }

    /// <summary>The body of <see cref="ReportBack"/>, run while holding the lock that orders reports.</summary>
    /// <param name="device">The device at the address that was searched from.</param>
    private void ReportIfSaved(WizDevice device)
    {
        var mayHoldAnother = !IsMarked(device)
            && unwritten.TryGetValue(device.Id, out var earlier)
            && earlier != device.IpAddress;

        // A dispatch can search from an address a refused move found; only the saved one is reported back.
        if (!mayHoldAnother || !IsSaved(device))
        {
            return;
        }

        BeforeReturnTaken?.Invoke();
        if (unwritten.TryRemove(device.Id, out var held))
        {
            Relocated?.Invoke(this, new WizDeviceRelocated(device.Id, device.IpAddress, device.IpAddress, held));
        }
    }

    /// <summary>Whether the file has the device at this address and MAC.</summary>
    /// <param name="device">The device to look for.</param>
    /// <returns>True when a saved record matches its id, address and MAC; false too when the file can't be read.</returns>
    private bool IsSaved(WizDevice device)
    {
        try
        {
            return store.Load().Devices.Any(saved => saved.Id == device.Id && StillBoundTo(saved, device));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The report can wait for a later search; the action waiting on this one mustn't fail for it.
            Debug.WriteLine($"Couldn't check Wiz device '{device.Name}' is saved at {device.IpAddress}: {ex.Message}");
            return false;
        }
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
    /// <returns>Whether the move was written, refused or couldn't be written.</returns>
    private SaveResult Save(WizDevice searched, WizDevice moved)
    {
        // The device has left this address, whether or not the write works. No search can clear the mark
        // while the write is pending, nor, once it's numbered, one that started before the write finished.
        stale[Binding(searched)] = long.MaxValue;

        // Only true once the saved record has been checked: reading the file can fail first.
        var allowed = false;
        try
        {
            BeforeWrite?.Invoke();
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
            return allowed ? SaveResult.Failed : SaveResult.Refused;
        }
        finally
        {
            stale[Binding(searched)] = Interlocked.Increment(ref markings);
        }

        return allowed ? SaveResult.Written : SaveResult.Refused;
    }

    /// <summary>What became of a move <see cref="Save"/> tried to write.</summary>
    private enum SaveResult
    {
        /// <summary>The new address is in the file.</summary>
        Written,

        /// <summary>The record had changed or gone, or another has the address, so nothing was written.</summary>
        Refused,

        /// <summary>The file couldn't be written.</summary>
        Failed,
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
