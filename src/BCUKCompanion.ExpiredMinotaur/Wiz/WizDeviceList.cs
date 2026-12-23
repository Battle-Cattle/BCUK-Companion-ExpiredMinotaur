using System.Globalization;
using System.Net;
using System.Text;

namespace BCUKCompanion.ExpiredMinotaur.Wiz;

/// <summary>A saved device with no MAC address that something answered discovery for, at its saved address.</summary>
/// <param name="Index">The saved entry's position in the device list.</param>
/// <param name="Device">The saved entry with the MAC address that answered filled in.</param>
/// <param name="ModuleName">The module name the device that answered reported.</param>
/// <param name="PickedAddress">The address of a device being added that reports the same MAC, or null.</param>
internal sealed record WizMacCandidate(int Index, WizDevice Device, string ModuleName, string? PickedAddress = null)
{
    /// <summary>Whether the module looks like a different kind of device (plug or light) from the saved entry.</summary>
    public bool IsTypeMismatch => WizModuleInference.InferDeviceType(ModuleName) != Device.DeviceType;
}

/// <summary>Rules for the configured list of WiZ devices, kept out of the settings window so they can be tested.</summary>
internal static class WizDeviceList
{
    /// <summary>Status line shown when an added or edited device's address is already in use.</summary>
    public const string DuplicateIpMessage = "A device with that IP address already exists.";

    /// <summary>The status line after a device was edited.</summary>
    /// <param name="removedActionCount">How many of its actions the edit made invalid and removed.</param>
    /// <returns>"Updated device.", plus how many actions were removed when there were any.</returns>
    public static string UpdatedMessage(int removedActionCount) =>
        removedActionCount > 0
            ? $"Updated device and removed {removedActionCount} action(s) no longer valid for it."
            : "Updated device.";

    /// <summary>The status line after a device was removed.</summary>
    /// <param name="removedActionCount">How many actions targeted it and were removed with it.</param>
    /// <returns>"Removed device.", plus how many actions were removed when there were any.</returns>
    public static string RemovedMessage(int removedActionCount) =>
        removedActionCount > 0
            ? $"Removed device and {removedActionCount} action(s) that referenced it."
            : "Removed device.";

    /// <summary>The question asked before a device is removed.</summary>
    /// <param name="deviceName">The name of the device being removed.</param>
    /// <param name="actionCount">How many mapped actions target it and will be removed with it.</param>
    /// <returns>A message naming the device, and the number of actions that go with it when there are any.</returns>
    public static string ConfirmRemoveMessage(string deviceName, int actionCount) =>
        actionCount > 0
            ? $"Remove '{DisplayName(deviceName)}'? This also removes {actionCount} mapped action(s) that use it."
            : $"Remove '{DisplayName(deviceName)}'?";

    /// <summary>The question asked before an edit that makes mapped actions invalid is applied.</summary>
    /// <param name="deviceName">The device's name after the edit.</param>
    /// <param name="actionCount">How many mapped actions the edit makes invalid.</param>
    /// <returns>A message saying how many of the device's actions will be removed.</returns>
    public static string ConfirmEditMessage(string deviceName, int actionCount) =>
        $"Saving these changes to '{DisplayName(deviceName)}' removes {actionCount} mapped action(s) that are no longer valid for it. Continue?";

    /// <summary>
    /// Whether another device in <paramref name="devices"/> already uses <paramref name="ipAddress"/>.
    /// Addresses that both parse are compared as addresses, so two spellings of the same IPv6
    /// address match; anything else is compared as text, ignoring case.
    /// </summary>
    /// <param name="devices">The configured devices.</param>
    /// <param name="ipAddress">The address being added or edited.</param>
    /// <param name="exceptId">The device being edited, which may keep its own address; <see langword="null"/> when adding.</param>
    /// <returns>True if a device other than <paramref name="exceptId"/> has the same address.</returns>
    public static bool IsDuplicateIp(IEnumerable<WizDevice> devices, string ipAddress, Guid? exceptId = null) =>
        devices.Any(d => d.Id != exceptId && SameAddress(d.IpAddress, ipAddress));

    /// <summary>Whether two device addresses point at the same host.</summary>
    /// <param name="a">One address as stored or typed.</param>
    /// <param name="b">The other address as stored or typed.</param>
    /// <returns>
    /// True when both are valid (see <see cref="WizAddress.IsValid"/>) and equal as addresses, or (if either
    /// isn't valid) the texts match ignoring case, so a shorthand like "192.168.1" never matches a real address.
    /// </returns>
    private static bool SameAddress(string a, string b) =>
        WizAddress.IsValid(a) && WizAddress.IsValid(b) && IPAddress.TryParse(a, out var left) && IPAddress.TryParse(b, out var right)
            ? left.Equals(right)
            : string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The device list entry to update for a device found at a new address, so a window opened
    /// before the move shows (and later saves) the new address rather than the old one.
    /// </summary>
    /// <param name="devices">The window's device list, possibly with unsaved edits.</param>
    /// <param name="relocated">The device that moved, and its old and new addresses.</param>
    /// <returns>
    /// The entry's index and the entry with the new address (other unsaved edits kept); or null when
    /// the device isn't in the list, the user has already changed its address, or another device
    /// already uses the new one.
    /// </returns>
    public static (int Index, WizDevice Device)? WithRelocation(IList<WizDevice> devices, WizDeviceRelocated relocated)
    {
        for (var i = 0; i < devices.Count; i++)
        {
            var device = devices[i];
            if (device.Id != relocated.DeviceId)
            {
                continue;
            }

            var held = SameAddress(device.IpAddress, relocated.OldIpAddress)
                || (relocated.UnwrittenIpAddress is { } unwritten && SameAddress(device.IpAddress, unwritten));
            return held
                && !IsDuplicateIp(devices, relocated.NewIpAddress, exceptId: device.Id)
                ? (i, device with { IpAddress = relocated.NewIpAddress })
                : null;
        }

        return null;
    }

    /// <summary>The status line when an edited device was removed from the list while its dialog was open.</summary>
    public const string EditedDeviceGoneMessage = "That device is no longer in the list.";

    /// <summary>
    /// Where an edit from the Edit Device dialog goes, and what it stores. The device may have been
    /// found at a new address while the dialog was open, so it's looked up by id, and an address the
    /// user didn't change in the dialog gives way to the one it has now.
    /// </summary>
    /// <param name="devices">The window's current device list.</param>
    /// <param name="opened">The device as it was when the dialog opened.</param>
    /// <param name="edited">The dialog's result.</param>
    /// <returns>
    /// The device's current index and the entry to store there (its MAC address dropped when the user changed the address);
    /// or null when it's no longer in the list.
    /// </returns>
    public static (int Index, WizDevice Device)? EditTarget(IList<WizDevice> devices, WizDevice opened, WizDevice edited)
    {
        var index = IndexOf(devices, edited.Id);
        if (index < 0)
        {
            return null;
        }

        var current = devices[index];
        if (SameAddress(edited.IpAddress, current.IpAddress))
        {
            // Already where the user wants it (perhaps by a move while the dialog was open): keep its verified MAC.
            return (index, edited with { IpAddress = current.IpAddress, MacAddress = current.MacAddress });
        }

        // A new address may be a different bulb, so the old MAC must not follow it (the next scan refills it).
        return SameAddress(edited.IpAddress, opened.IpAddress)
            ? (index, edited with { IpAddress = current.IpAddress })
            : (index, edited with { MacAddress = null });
    }

    /// <summary>The position of the device with <paramref name="id"/>.</summary>
    /// <param name="devices">The device list to search.</param>
    /// <param name="id">The device's <see cref="WizDevice.Id"/>.</param>
    /// <returns>Its index, or -1 when it isn't in the list.</returns>
    public static int IndexOf(IList<WizDevice> devices, Guid id)
    {
        for (var i = 0; i < devices.Count; i++)
        {
            if (devices[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>The status line after a device in the open window was found at a new address.</summary>
    /// <param name="device">The device at its new address.</param>
    /// <returns>A message naming the device and its new address.</returns>
    public static string RelocatedMessage(WizDevice device) =>
        $"'{DisplayName(device.Name)}' stopped answering at its old address and was found at {device.IpAddress}.";

    /// <summary>Whether two MAC addresses are the same, ignoring case and any ':' or '-' separators.</summary>
    /// <param name="a">One MAC address, or null.</param>
    /// <param name="b">The other MAC address, or null.</param>
    /// <returns>True when both are present, not blank, and name the same hardware address.</returns>
    public static bool SameMac(string? a, string? b) =>
        NormalizeMac(a) is { Length: > 0 } left && string.Equals(left, NormalizeMac(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Fills in the MAC address of devices saved without one, from discovery replies at the same
    /// IP address, so devices added before MAC addresses were recorded (or whose address was edited)
    /// can be found again later. Another device could hold the address, so callers confirm the result
    /// with the user (see <see cref="ConfirmMacBindingMessage"/>) before saving it, and can ask
    /// separately about a reply that is a different kind of device (plug or light) from the saved
    /// entry (<see cref="WizMacCandidate.IsTypeMismatch"/>). Devices with no address are skipped, and so
    /// is a MAC address another saved device already has: two entries sharing one would let relocation
    /// move the wrong one.
    /// </summary>
    /// <param name="devices">The saved devices.</param>
    /// <param name="replies">Every device that answered discovery.</param>
    /// <param name="picked">The devices about to be added from the same scan, or null for none.</param>
    /// <returns>A candidate for each device that something with a MAC address answered for.</returns>
    public static IReadOnlyList<WizMacCandidate> WithDiscoveredMacs(
        IReadOnlyList<WizDevice> devices, IEnumerable<WizDiscoveredDevice> replies, IReadOnlyList<WizDevice>? picked = null)
    {
        var replyByAddress = replies
            .Where(r => r.MacAddress is not null)
            .GroupBy(r => r.IpAddress)
            .ToDictionary(g => g.Key, g => g.First());
        var candidates = new List<WizMacCandidate>();
        for (var i = 0; i < devices.Count; i++)
        {
            if (devices[i].MacAddress is null
                && devices[i].IpAddress is { } ip
                && replyByAddress.TryGetValue(ip, out var reply)
                && !IsMacTaken(devices, reply.MacAddress))
            {
                var other = picked?.FirstOrDefault(d => SameMac(d.MacAddress, reply.MacAddress) && !SameAddress(d.IpAddress, ip));
                candidates.Add(new WizMacCandidate(i, devices[i] with { MacAddress = reply.MacAddress }, reply.ModuleName, other?.IpAddress));
            }
        }

        return candidates;
    }

    /// <summary>
    /// Where a confirmed MAC goes. The confirmation dialog is modal but the window's list can still change
    /// meanwhile (a relocation adopted, say), so the entry is looked up again by id and only its MAC is set.
    /// </summary>
    /// <param name="devices">The window's current device list.</param>
    /// <param name="candidate">The device as discovery proposed it: the saved entry's address, plus the MAC that answered.</param>
    /// <returns>
    /// The entry's current index and the entry with just the MAC added; or null when it's gone, already
    /// has a MAC, no longer has the address discovery answered at, or another entry has that MAC.
    /// </returns>
    public static (int Index, WizDevice Device)? WithConfirmedMac(IList<WizDevice> devices, WizDevice candidate)
    {
        var index = IndexOf(devices, candidate.Id);
        if (index < 0)
        {
            return null;
        }

        var current = devices[index];
        return current.MacAddress is null
            && string.Equals(current.IpAddress, candidate.IpAddress, StringComparison.OrdinalIgnoreCase)
            && !IsMacTaken(devices, candidate.MacAddress)
            ? (index, current with { MacAddress = candidate.MacAddress })
            : null;
    }

    /// <summary>The status line when a discovered device was added without its MAC address, because another entry has it.</summary>
    public const string MacInUseMessage =
        "Added without a MAC address that another device already has, so it can't be followed to a new address.";

    /// <summary>
    /// Splits discovery's candidates into the groups asked about separately: the same kind of device, then a
    /// different kind, then any whose MAC address also answered for another entry or for a device being
    /// added (same kind first).
    /// </summary>
    /// <param name="candidates">Every candidate from <see cref="WithDiscoveredMacs"/>.</param>
    /// <returns>The non-empty groups, in the order to ask about them.</returns>
    public static IReadOnlyList<IReadOnlyList<WizMacCandidate>> PromptGroups(IReadOnlyList<WizMacCandidate> candidates)
    {
        var shared = SharedMacs(candidates);
        return candidates
            .OrderBy(c => c.IsTypeMismatch)
            .GroupBy(c => shared.Contains(c.Device.MacAddress) || c.PickedAddress is not null ? 2 : Convert.ToInt32(c.IsTypeMismatch))
            .OrderBy(g => g.Key)
            .Select(g => (IReadOnlyList<WizMacCandidate>)g.ToList())
            .ToList();
    }

    /// <summary>Whether the confirmation for these candidates should have No preselected.</summary>
    /// <param name="candidates">The devices asked about together.</param>
    /// <returns>True when one is a different kind of device, or its MAC address answered more than once.</returns>
    public static bool DefaultsToNo(IReadOnlyList<WizMacCandidate> candidates) =>
        candidates.Any(c => c.IsTypeMismatch || c.PickedAddress is not null) || SharedMacs(candidates).Count > 0;

    /// <summary>The MAC addresses that more than one candidate reports.</summary>
    /// <param name="candidates">The candidates to compare.</param>
    /// <returns>Those addresses as the candidates write them, matched ignoring case and separators.</returns>
    private static HashSet<string?> SharedMacs(IEnumerable<WizMacCandidate> candidates) =>
        candidates
            .GroupBy(c => NormalizeMac(c.Device.MacAddress), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .SelectMany(g => g.Select(c => c.Device.MacAddress))
            .ToHashSet();

    /// <summary>
    /// The candidates that can still be stored, checked just before asking about them: the list may have
    /// gained a binding since discovery.
    /// </summary>
    /// <param name="devices">The window's current device list.</param>
    /// <param name="candidates">The candidates about to be asked about together.</param>
    /// <returns>Those <see cref="WithConfirmedMac"/> would accept.</returns>
    public static IReadOnlyList<WizMacCandidate> StillOfferable(IList<WizDevice> devices, IEnumerable<WizMacCandidate> candidates) =>
        candidates.Where(c => WithConfirmedMac(devices, c.Device) is not null).ToList();

    /// <summary>A device about to be added, with its MAC address dropped if a saved entry already has it.</summary>
    /// <param name="devices">The window's current device list.</param>
    /// <param name="device">The device to add.</param>
    /// <returns><paramref name="device"/>, without a MAC address when another entry holds the same one.</returns>
    public static WizDevice WithUnusedMac(IEnumerable<WizDevice> devices, WizDevice device) =>
        IsMacTaken(devices, device.MacAddress) ? device with { MacAddress = null } : device;

    /// <summary>Whether any saved device already has a MAC address.</summary>
    /// <param name="devices">The saved devices.</param>
    /// <param name="mac">The MAC address a discovery reply reported, or null.</param>
    /// <returns>True when one of them has the same hardware address.</returns>
    private static bool IsMacTaken(IEnumerable<WizDevice> devices, string? mac) =>
        devices.Any(d => SameMac(d.MacAddress, mac));

    /// <summary>The question asked before discovered MAC addresses are stored on saved devices.</summary>
    /// <param name="candidates">The devices that would gain a MAC address, at their saved addresses.</param>
    /// <returns>
    /// A message naming each device with its address and the MAC that answered there (and, where the
    /// reply is a different kind of device, its module), asking whether they are the same physical devices,
    /// and warning when one MAC address answered for several of them.
    /// </returns>
    public static string ConfirmMacBindingMessage(IReadOnlyList<WizMacCandidate> candidates) =>
        "Discovery found devices answering at the saved addresses of these entries:\n\n"
        + string.Join("\n", candidates.Select(DescribeCandidate))
        + "\n\nSaving the MAC lets actions follow that device if its IP address changes. "
        + "Only choose Yes if each one is the same physical device as the saved entry."
        + (SharedMacs(candidates).Count > 0
            ? "\n\nThe same MAC answered for more than one of these entries. Only the first one listed with it gets it."
            : string.Empty);

    /// <summary>One line of <see cref="ConfirmMacBindingMessage"/>.</summary>
    /// <param name="candidate">The device and the reply at its address.</param>
    /// <returns>
    /// The device's name, address and MAC, plus both kinds and the module name when they differ, and the
    /// address of a device being added with the same MAC.
    /// </returns>
    private static string DescribeCandidate(WizMacCandidate candidate)
    {
        var device = candidate.Device;
        var line = $"  {DisplayName(device.Name)} - {device.IpAddress} - MAC {device.MacAddress}";
        if (candidate.PickedAddress is { } picked)
        {
            line += $" (the device you're adding at {picked} reports this MAC too: Yes gives it to this entry, No leaves it with the new device)";
        }

        return candidate.IsTypeMismatch
            ? $"{line} (saved as a {KindName(device.DeviceType)}, but module \"{DisplayModuleName(candidate.ModuleName)}\" looks like a "
                + $"{KindName(WizModuleInference.InferDeviceType(candidate.ModuleName))})"
            : line;
    }

    /// <summary>The longest device name shown in a prompt or given to a discovered device.</summary>
    private const int MaxDeviceNameLength = 64;

    /// <summary>
    /// A device name fit for one line of a prompt: a discovered device is named by whatever answered on
    /// the LAN, so control and formatting characters are dropped and the length capped.
    /// </summary>
    /// <param name="name">The name as stored or reported.</param>
    /// <returns>The cleaned name.</returns>
    public static string DisplayName(string name)
    {
        // By rune, not char: some formatting characters are surrogate pairs, and the cap mustn't split one.
        var cleaned = new StringBuilder(MaxDeviceNameLength);
        foreach (var rune in name.EnumerateRunes().Where(IsDisplayable))
        {
            if (cleaned.Length + rune.Utf16SequenceLength > MaxDeviceNameLength)
            {
                break;
            }

            cleaned.Append(rune.ToString());
        }

        return cleaned.ToString();
    }

    /// <summary>Whether a character can be shown in a one-line device name.</summary>
    /// <param name="rune">The character.</param>
    /// <returns>False for control, formatting, and line or paragraph separator characters.</returns>
    private static bool IsDisplayable(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    /// <summary>The longest module name shown in a prompt; real ones are about 20 characters.</summary>
    private const int MaxModuleNameLength = 40;

    /// <summary>
    /// A module name made safe to put in a prompt. It is free text from whatever answered on the LAN, so it
    /// mustn't be able to add lines, reorder the text or close the quotes it is shown in. Real names are
    /// plain ASCII, so nothing else is kept.
    /// </summary>
    /// <param name="moduleName">The module name the device reported.</param>
    /// <returns>Its printable ASCII characters other than <c>"</c>, cut to <see cref="MaxModuleNameLength"/>.</returns>
    private static string DisplayModuleName(string moduleName) =>
        new(moduleName.Where(c => c is >= ' ' and <= '~' and not '"').Take(MaxModuleNameLength).ToArray());

    /// <summary>How a device type reads in a sentence.</summary>
    /// <param name="type">The device type.</param>
    /// <returns>"plug" or "light".</returns>
    private static string KindName(WizDeviceType type) => type == WizDeviceType.Plug ? "plug" : "light";

    /// <summary>Strips the separators and whitespace from a MAC address.</summary>
    /// <param name="mac">The MAC address as written, or null.</param>
    /// <returns>Just its hex digits (empty for a blank one), or null for null.</returns>
    internal static string? NormalizeMac(string? mac) =>
        mac?.Replace(":", string.Empty).Replace("-", string.Empty).Trim();
}
