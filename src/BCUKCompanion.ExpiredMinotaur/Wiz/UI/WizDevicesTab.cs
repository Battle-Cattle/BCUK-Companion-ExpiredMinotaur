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
/// <param name="BuildContext">The context mapped actions validate against, over the current device list.</param>
public sealed record WizDevicesTabHost(
    Action<string> ShowStatus,
    Func<Func<IEventAction, bool>, int> RemoveActions,
    Action RefreshActions,
    Func<IEventActionContext> BuildContext);

/// <summary>
/// The Actions window's "Devices" tab: the WiZ device list and its Add/Edit/Remove/Discover
/// buttons. Editing or removing a device also drops the mapped actions it made invalid.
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
    internal Func<IReadOnlyList<WizDevice>, bool> ConfirmMacBindings { get; set; } = candidates =>
        System.Windows.MessageBox.Show(
            WizDeviceList.ConfirmMacBindingMessage(candidates),
            "Confirm devices",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question) == MessageBoxResult.Yes;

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
    /// made invalid (e.g. SetColor on a device that no longer supports color). A move to a new
    /// address while the dialog was open is kept unless the dialog changed the address too.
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

        if (WizDeviceList.EditTarget(devices, selected, updated) is not var (index, device))
        {
            host.ShowStatus(WizDeviceList.EditedDeviceGoneMessage);
            return;
        }

        if (WizDeviceList.IsDuplicateIp(devices, device.IpAddress, exceptId: device.Id))
        {
            host.ShowStatus(WizDeviceList.DuplicateIpMessage);
            return;
        }

        devices[index] = device;

        var context = host.BuildContext();
        var removedActionCount = host.RemoveActions(
            a => a is WizDeviceActionBase d && d.DeviceId == device.Id && d.Validate(context).Count > 0);

        // Even with nothing removed: the actions' descriptions include the device's name.
        host.RefreshActions();
        host.ShowStatus(WizDeviceList.UpdatedMessage(removedActionCount));
    }

    /// <summary>Removes the selected device and every action that targeted it.</summary>
    private void OnRemoveDevice()
    {
        if (devicesList.SelectedItem is not WizDevice selected)
        {
            host.ShowStatus("Select a device to remove.");
            return;
        }

        devices.Remove(selected);

        var removedActionCount = host.RemoveActions(a => a is WizDeviceActionBase d && d.DeviceId == selected.Id);
        host.ShowStatus(WizDeviceList.RemovedMessage(removedActionCount));
    }

    /// <summary>
    /// Fills in the MAC address of saved devices that answered discovery, if the user confirms they
    /// are the same physical devices (devices saved before MAC addresses were recorded, or whose
    /// address was edited, pick theirs up from a scan).
    /// </summary>
    /// <param name="replies">Every device that answered discovery.</param>
    private void StoreConfirmedMacs(IEnumerable<WizDiscoveredDevice> replies)
    {
        var candidates = WizDeviceList.WithDiscoveredMacs(devices, replies).Select(u => u.Device).ToList();
        if (candidates.Count == 0 || !ConfirmMacBindings(candidates))
        {
            return;
        }

        // The list may have changed while the confirmation was open, so each entry is looked up again.
        foreach (var candidate in candidates)
        {
            if (WizDeviceList.WithConfirmedMac(devices, candidate) is var (index, device))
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

        StoreConfirmedMacs(dialog.Replies);

        if (!added)
        {
            return;
        }

        var skipped = false;
        foreach (var device in dialog.AddedDevices)
        {
            if (WizDeviceList.IsDuplicateIp(devices, device.IpAddress))
            {
                skipped = true;
                continue;
            }

            devices.Add(device);
        }

        if (skipped)
        {
            host.ShowStatus(WizDeviceList.DuplicateIpMessage);
        }
    }
}
