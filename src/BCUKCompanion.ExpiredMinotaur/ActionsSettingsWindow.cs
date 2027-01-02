using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using BCUKCompanion.Core;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.ExpiredMinotaur.FootPedal;
using BCUKCompanion.ExpiredMinotaur.FootPedal.UI;
using BCUKCompanion.ExpiredMinotaur.Treadmill;
using BCUKCompanion.ExpiredMinotaur.Treadmill.UI;
using BCUKCompanion.ExpiredMinotaur.Wiz;
using BCUKCompanion.ExpiredMinotaur.Wiz.UI;
using BCUKCompanion.TrayApp.Actions;
using TabControl = System.Windows.Controls.TabControl;

namespace BCUKCompanion.ExpiredMinotaur;

/// <summary>What the Actions window can do without.</summary>
/// <param name="GetCompanionClient">Returns the shell's current client, for live reward and command names; null for local suggestions only.</param>
/// <param name="Relocator">Finds devices that moved while actions run; while the window is open, a move updates its device list. Null for none.</param>
/// <param name="Pedals">Detects pedals for the Pedals tab; null leaves "Detect pedal" off.</param>
internal sealed record ActionsWindowOptions(
    Func<CompanionClient?>? GetCompanionClient = null,
    WizDeviceRelocator? Relocator = null,
    PedalService? Pedals = null);

/// <summary>
/// The single settings window for every integration: a "Devices" tab for Wiz devices
/// (<see cref="WizDevicesTab"/>), a treadmill connection panel (<see cref="TreadmillPanel"/>),
/// a "Shortcuts" tab for keyboard shortcuts, a "Pedals" tab for foot pedals (<see cref="PedalsTab"/>),
/// and one "Event Mappings" tab whose actions can mix Wiz and Treadmill (and Delay) kinds in the
/// same mapping — replacing the old separate WizSettingsWindow/TreadmillSettingsWindow, each of
/// which only let a mapping use its own integration's action kinds.
/// </summary>
public sealed class ActionsSettingsWindow : EventActionMappingsWindow<ActionsConfig>
{
    private readonly WizClient wizClient;
    private readonly TreadmillClient treadmillClient;
    private readonly ObservableCollection<WizDevice> devices;
    private readonly ObservableCollection<PedalDraft> pedals;
    private readonly PedalsTab pedalsTab;

    /// <summary>Opens the window on the store's saved devices and mappings.</summary>
    /// <param name="configStore">Loads the initial config and saves the edited one.</param>
    /// <param name="wizClient">Used by device discovery and the Test button.</param>
    /// <param name="treadmillClient">The shared treadmill connection the top panel controls.</param>
    /// <param name="options">The optional services; null for none of them.</param>
    internal ActionsSettingsWindow(
        ActionsConfigStore configStore,
        WizClient wizClient,
        TreadmillClient treadmillClient,
        ActionsWindowOptions? options = null)
        : base(configStore, configStore.Load(), options?.GetCompanionClient)
    {
        this.wizClient = wizClient;
        this.treadmillClient = treadmillClient;
        devices = new ObservableCollection<WizDevice>(InitialConfig.Devices);

        Title = "Actions";
        Width = 720;
        Height = 640;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var treadmillPanel = new TreadmillPanel(treadmillClient);
        var devicesTab = new WizDevicesTab(
            devices,
            wizClient,
            new WizDevicesTabHost(message => StatusText.Text = message, RemoveActions, RefreshDeviceLabels, CountActions));

        pedals = new ObservableCollection<PedalDraft>(InitialConfig.Pedals.OfType<Pedal>().Select(p => new PedalDraft(p)));
        pedalsTab = new PedalsTab(
            pedals,
            (InitialConfig.PedalDoubleTapMs, InitialConfig.PedalHoldMs),
            new PedalsTabHost(
                BuildPedalActionList,
                options?.Pedals is { } pedalService ? pedalService.Detect : null,
                message => StatusText.Text = message));

        var tabs = new TabControl
        {
            Margin = new Thickness(12, 12, 12, 0),
        };
        tabs.Items.Add(new TabItem { Header = "Devices", Content = devicesTab });
        tabs.Items.Add(new TabItem { Header = "Event Mappings", Content = BuildMappingsTab() });

        tabs.Items.Add(new TabItem { Header = "Shortcuts", Content = BuildShortcutsTab() });
        tabs.Items.Add(new TabItem { Header = "Pedals", Content = pedalsTab });

        var bottomPanel = BuildFooter();

        var root = new DockPanel();
        DockPanel.SetDock(treadmillPanel, Dock.Top);
        DockPanel.SetDock(bottomPanel, Dock.Bottom);
        root.Children.Add(treadmillPanel);
        root.Children.Add(bottomPanel);
        root.Children.Add(tabs);

        Content = root;

        RefreshRewardTitleSuggestions();

        Closed += (_, _) =>
        {
            treadmillPanel.Detach();
            pedalsTab.CancelDetection();
        };

        if (options?.Relocator is { } relocator)
        {
            // Raised on the action's thread; the device list belongs to the UI thread.
            EventHandler<WizDeviceRelocated> onRelocated = (_, e) => Dispatcher.InvokeAsync(() => OnDeviceRelocated(e));
            relocator.Relocated += onRelocated;
            Closed += (_, _) => relocator.Relocated -= onRelocated;
        }
    }

    /// <summary>
    /// Shows a device's new address, found while an action ran, in the device list, so a later
    /// Save keeps it instead of writing the old one back. A device whose address the user has
    /// already changed here is left alone.
    /// </summary>
    /// <param name="relocated">The device that moved, and its old and new addresses.</param>
    internal void OnDeviceRelocated(WizDeviceRelocated relocated)
    {
        if (WizDeviceList.WithRelocation(devices, relocated) is not var (index, device))
        {
            return;
        }

        devices[index] = device;
        StatusText.Text = WizDeviceList.RelocatedMessage(device);
    }

    /// <summary>Counts the mapped actions a predicate matches, without removing any.</summary>
    /// <param name="matches">Returns true for each action to count.</param>
    /// <returns>The number of matching actions across all mappings, shortcuts and pedals.</returns>
    private int CountActions(Func<IEventAction, bool> matches)
    {
        var count = 0;
        // Only the shell can see the Shortcuts tab's actions, so count while asking it to remove none.
        RemoveActions(action =>
        {
            count += matches(action) ? 1 : 0;
            return false;
        });
        return count;
    }

    /// <summary>Redraws the action lists that name devices, after one was renamed.</summary>
    private void RefreshDeviceLabels()
    {
        RefreshActionsList();
        pedalsTab.RefreshActions();
    }

    /// <summary>The shell's actions list for one way of pressing the selected pedal.</summary>
    /// <param name="gesture">How the pedal is pressed.</param>
    /// <param name="selected">Returns the selected pedal, or null.</param>
    /// <returns>The list.</returns>
    private ActionListView BuildPedalActionList(PedalGesture gesture, Func<PedalDraft?> selected) => BuildActionList(
        () => selected()?.ActionsFor(gesture),
        () => pedals.Select(p => p.ActionsFor(gesture)),
        "Add or select a pedal first.",
        () => $"{selected()?.Name} ({PedalListener.Describe(gesture)})");

    /// <summary>Snapshots the window's current devices and mappings for saving or testing.</summary>
    /// <returns>
    /// A new config holding copies of the device list and the mappings, and the pedals and press times on the Pedals tab.
    /// The shell fills in the shortcuts when it saves.
    /// </returns>
    protected override ActionsConfig BuildConfig() => new()
    {
        Devices = devices.ToList(),
        Mappings = Mappings.ToList(),
        Pedals = pedals.Select(p => p.ToPedal()).ToList(),
        PedalDoubleTapMs = pedalsTab.DoubleTapMs,
        PedalHoldMs = pedalsTab.HoldMs,
    };

    /// <summary>The Wiz and treadmill contexts the mapped actions validate and run against.</summary>
    /// <returns>A composite of a Wiz context over the window's device list and a treadmill context.</returns>
    protected override IEventActionContext BuildContext() =>
        new CompositeEventActionContext(new WizActionContext(wizClient, devices), new TreadmillActionContext(treadmillClient));

    /// <summary>
    /// The categories the shell's Add/Edit Action dialog offers, before its built-in Delay.
    /// </summary>
    /// <returns>The Wiz editor (over the window's device list) and the treadmill editor.</returns>
    protected override IEnumerable<EventActionEditor> CreateActionEditors() =>
        [new WizActionEditor(devices), new TreadmillActionEditor()];
}
