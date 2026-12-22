using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.ExpiredMinotaur.Wiz.Actions;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;
using Orientation = System.Windows.Controls.Orientation;

namespace BCUKCompanion.ExpiredMinotaur.Wiz.UI;

/// <summary>What the Devices tab needs from the window that hosts it.</summary>
/// <param name="ShowStatus">Shows a message in the window's status line.</param>
/// <param name="RemoveActions">Removes every mapped action the predicate matches and returns how many it removed.</param>
/// <param name="RefreshActions">Redraws the mappings' action lists, e.g. after a device was renamed.</param>
/// <param name="CountActions">Counts the mapped actions the predicate matches, leaving them in place.</param>
public sealed record WizDevicesTabHost(
    Action<string> ShowStatus,
    Func<Func<IEventAction, bool>, int> RemoveActions,
    Action RefreshActions,
    Func<Func<IEventAction, bool>, int> CountActions);

/// <summary>
/// The Actions window's "Devices" tab: the WiZ device list and its Add/Edit/Remove/Discover
/// buttons. Editing or removing a device also drops the mapped actions it made invalid, after asking.
/// </summary>
public sealed class WizDevicesTab : DockPanel
{
    private readonly ObservableCollection<WizDevice> devices;
    private readonly WizClient wizClient;
    private readonly WizDevicesTabHost host;

    private readonly ListBox devicesList = new() { Margin = new Thickness(0, 0, 0, 8), MinHeight = 200 };

    /// <summary>Shows a dialog modally and returns its result; tests replace it to drive the dialog.</summary>
    internal Func<Window, bool?> ShowDialogWindow { get; set; } = window => window.ShowDialog();

    /// <summary>
    /// Asks whether devices that answered discovery at saved addresses are the same physical devices
    /// (true to store their MAC addresses); tests replace it.
    /// </summary>
    internal Func<IReadOnlyList<WizMacCandidate>, bool> ConfirmMacBindings { get; set; } = candidates =>
        System.Windows.MessageBox.Show(
            WizDeviceList.ConfirmMacBindingMessage(candidates),
            "Confirm devices",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            WizDeviceList.DefaultsToNo(candidates) ? MessageBoxResult.No : MessageBoxResult.Yes) == MessageBoxResult.Yes;

    /// <summary>Asks whether to go ahead with a change that removes something (true to go ahead); tests replace it.</summary>
    internal Func<string, bool> ConfirmRemoval { get; set; } = question =>
        System.Windows.MessageBox.Show(
            question,
            "Confirm removal",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes;

    /// <summary>Builds the tab over <paramref name="devices"/>, which it edits in place.</summary>
    /// <param name="devices">The window's device list; the tab adds, replaces and removes entries in it.</param>
    /// <param name="wizClient">Used by LAN discovery.</param>
    /// <param name="host">The window's status line and mapping hooks.</param>
    public WizDevicesTab(ObservableCollection<WizDevice> devices, WizClient wizClient, WizDevicesTabHost host)
    {
        this.devices = devices;
        this.wizClient = wizClient;
        this.host = host;
        Margin = new Thickness(0, 12, 0, 12);

        devicesList.ItemsSource = devices;

        var buttonPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                CreateButton("Add", 80, OnAddDevice),
                CreateButton("Edit", 80, OnEditDevice),
                CreateButton("Remove", 80, OnRemoveDevice),
                CreateButton("Discover...", 90, OnDiscoverDevices, isLast: true),
            },
        };

        SetDock(buttonPanel, Dock.Bottom);
        Children.Add(buttonPanel);
        Children.Add(devicesList);
    }

    /// <summary>Creates one of the tab's buttons.</summary>
    /// <param name="content">The button's caption.</param>
    /// <param name="width">The button's width in device-independent pixels.</param>
    /// <param name="onClick">Runs when the button is clicked.</param>
    /// <param name="isLast">Whether it's the last button in the row, which gets no right margin.</param>
    /// <returns>The button.</returns>
    private static Button CreateButton(string content, double width, Action onClick, bool isLast = false)
    {
        var button = new Button { Content = content, Width = width, Margin = new Thickness(0, 0, isLast ? 0 : 8, 0) };
        button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>Adds a device from the edit dialog, rejecting a duplicate IP address.</summary>
    private void OnAddDevice()
    {
        var dialog = new WizDeviceEditDialog { Owner = Window.GetWindow(this) };
        if (ShowDialogWindow(dialog) != true || dialog.Result is not { } device)
        {
            return;
        }

        if (WizDeviceList.IsDuplicateIp(devices, device.IpAddress))
        {
            host.ShowStatus(WizDeviceList.DuplicateIpMessage);
            return;
        }

        devices.Add(device);
    }

    /// <summary>
    /// Replaces the selected device with the edited one and removes any of its actions the edit
    /// made invalid (e.g. SetColor on a device that no longer supports color), asking first when
    /// there are any. A move to a new address while a dialog was open is kept unless the edit
    /// changed the address too.
    /// </summary>
    private void OnEditDevice()
    {
        if (devicesList.SelectedItem is not WizDevice selected)
        {
            host.ShowStatus("Select a device to edit.");
            return;
        }

        var dialog = new WizDeviceEditDialog(selected) { Owner = Window.GetWindow(this) };
        if (ShowDialogWindow(dialog) != true || dialog.Result is not { } updated)
        {
            return;
        }

        if (ResolveEdit(selected, updated) is not var (_, proposed) || !ConfirmInvalidatedActions(proposed))
        {
            return;
        }

        // The list may have changed while the confirmation was open, so the edit is resolved again.
        if (ResolveEdit(selected, updated) is not var (index, device))
        {
            return;
        }

        devices[index] = device;
        var removedActionCount = host.RemoveActions(InvalidatedBy(device));

        // Even with nothing removed: the actions' descriptions include the device's name.
        host.RefreshActions();
        host.ShowStatus(WizDeviceList.UpdatedMessage(removedActionCount));
    }

    /// <summary>Works out where an edit goes and what it stores, saying why when it can't be applied.</summary>
    /// <param name="opened">The device as it was when the edit dialog opened.</param>
    /// <param name="edited">The dialog's result.</param>
    /// <returns>The index and entry to store; or null when the device is gone or the address is taken.</returns>
    private (int Index, WizDevice Device)? ResolveEdit(WizDevice opened, WizDevice edited)
    {
        if (WizDeviceList.EditTarget(devices, opened, edited) is not var (index, device))
        {
            host.ShowStatus(WizDeviceList.EditedDeviceGoneMessage);
            return null;
        }

        if (WizDeviceList.IsDuplicateIp(devices, device.IpAddress, exceptId: device.Id))
        {
            host.ShowStatus(WizDeviceList.DuplicateIpMessage);
            return null;
        }

        return (index, device);
    }

    /// <summary>Asks before an edit that would remove mapped actions.</summary>
    /// <param name="edited">The entry the edit would store.</param>
    /// <returns>True when no action would be removed, or the user agreed to remove them.</returns>
    private bool ConfirmInvalidatedActions(WizDevice edited)
    {
        var count = host.CountActions(InvalidatedBy(edited));
        return count == 0 || ConfirmRemoval(WizDeviceList.ConfirmEditMessage(edited.Name, count));
    }

    /// <summary>Matches the device's actions that would be invalid once <paramref name="edited"/> is stored.</summary>
    /// <param name="edited">The entry the edit stores.</param>
    /// <returns>True for each action targeting the device that fails validation against the new entry.</returns>
    private Func<IEventAction, bool> InvalidatedBy(WizDevice edited)
    {
        var context = new WizActionContext(wizClient, [edited]);
        return a => a is WizDeviceActionBase d && d.DeviceId == edited.Id && d.Validate(context).Count > 0;
    }

    /// <summary>Removes the selected device and every action that targeted it, if the user confirms.</summary>
    private void OnRemoveDevice()
    {
        if (devicesList.SelectedItem is not WizDevice selected)
        {
            host.ShowStatus("Select a device to remove.");
            return;
        }

        Func<IEventAction, bool> targetsSelected = a => a is WizDeviceActionBase d && d.DeviceId == selected.Id;
        if (!ConfirmRemoval(WizDeviceList.ConfirmRemoveMessage(selected.Name, host.CountActions(targetsSelected))))
        {
            return;
        }

        // By id: a relocation adopted while the confirmation was open replaces the entry.
        var index = WizDeviceList.IndexOf(devices, selected.Id);
        if (index >= 0)
        {
            devices.RemoveAt(index);
        }

        var removedActionCount = host.RemoveActions(targetsSelected);
        host.ShowStatus(WizDeviceList.RemovedMessage(removedActionCount));
    }

    /// <summary>
    /// Fills in the MAC address of saved devices that answered discovery, if the user confirms they
    /// are the same physical devices (devices saved before MAC addresses were recorded, or whose
    /// address was edited, pick theirs up from a scan). Replies that are a different kind of device
    /// from the saved entry are asked about separately, so declining them keeps the rest.
    /// </summary>
    /// <param name="replies">Every device that answered discovery.</param>
    /// <param name="picked">The devices about to be added from the same scan.</param>
    private void StoreConfirmedMacs(IEnumerable<WizDiscoveredDevice> replies, IReadOnlyList<WizDevice> picked)
    {
        foreach (var group in WizDeviceList.PromptGroups(WizDeviceList.WithDiscoveredMacs(devices, replies, picked)))
        {
            // Checked per group: storing the first group's addresses can rule out some of the next one's.
            StoreIfConfirmed(WizDeviceList.StillOfferable(devices, group));
        }
    }

    /// <summary>Stores the candidates' MAC addresses if the user confirms them.</summary>
    /// <param name="candidates">The devices asked about together.</param>
    private void StoreIfConfirmed(IReadOnlyList<WizMacCandidate> candidates)
    {
        if (candidates.Count == 0 || !ConfirmMacBindings(candidates))
        {
            return;
        }

        // The list may have changed while the confirmation was open, so each entry is looked up again.
        foreach (var candidate in candidates)
        {
            if (WizDeviceList.WithConfirmedMac(devices, candidate.Device) is var (index, device))
            {
                devices[index] = device;
            }
        }
    }

    /// <summary>
    /// Adds the devices picked in the LAN discovery dialog, and (after confirming) fills in the MAC
    /// address of known devices that answered. A pick whose address a device took while the dialog was open (found
    /// at a new address) is skipped.
    /// </summary>
    private void OnDiscoverDevices()
    {
        var dialog = new WizDiscoverDevicesDialog(wizClient, devices.Select(d => d.IpAddress).ToList()) { Owner = Window.GetWindow(this) };
        bool added = ShowDialogWindow(dialog) == true;

        StoreConfirmedMacs(dialog.Replies, dialog.AddedDevices);

        if (!added)
        {
            return;
        }

        AddDiscovered(dialog.AddedDevices);
    }

    /// <summary>
    /// Adds the devices picked in the discovery dialog, skipping any whose address is taken and leaving
    /// off a MAC address another entry has, and says so in the status line.
    /// </summary>
    /// <param name="picked">The devices the user chose to add.</param>
    private void AddDiscovered(IEnumerable<WizDevice> picked)
    {
        string? problem = null;
        foreach (var device in picked)
        {
            if (WizDeviceList.IsDuplicateIp(devices, device.IpAddress))
            {
                problem = WizDeviceList.DuplicateIpMessage;
                continue;
            }

            var added = WizDeviceList.WithUnusedMac(devices, device);
            if (added != device)
            {
                problem ??= WizDeviceList.MacInUseMessage;
            }

            devices.Add(added);
        }

        if (problem is not null)
        {
            host.ShowStatus(problem);
        }
    }
}
