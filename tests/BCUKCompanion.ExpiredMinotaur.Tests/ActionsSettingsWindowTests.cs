using System.Reflection;
using System.Windows.Controls;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.ExpiredMinotaur.Tests.Treadmill;
using BCUKCompanion.ExpiredMinotaur.Treadmill;
using BCUKCompanion.ExpiredMinotaur.Treadmill.UI;
using BCUKCompanion.ExpiredMinotaur.Wiz;
using BCUKCompanion.ExpiredMinotaur.Wiz.Actions;
using BCUKCompanion.ExpiredMinotaur.Wiz.UI;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests;

public sealed class ActionsSettingsWindowTests
{
    private static readonly WizDevice Desk = new(Guid.NewGuid(), "Desk", "192.168.1.20", WizDeviceType.Light, true, true, true);

    // Takes the window as an object, so this class's own signatures name no WPF type (see WindowsOnly).
    private static object? CallProtected(object window, string name)
    {
        var type = window.GetType();
        var method = type.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(type.Name, name);
        return method.Invoke(window, null);
    }

    [SkippableFact]
    public void ShowsTheTreadmillPanelAndEveryTab()
    {
        WindowsOnly.Skip();
        using var temp = new TempActionsStore();
        var treadmill = new FakeTreadmill();
        WpfTest.Run(() =>
        {
            var window = new ActionsSettingsWindow(temp.Store, new WizClient(), treadmill.Client);

            Assert.Equal("Actions", window.Title);
            Assert.Single(WpfTest.All<TreadmillPanel>(window));
            Assert.Equal(
                ["Devices", "Event Mappings", "Shortcuts", "Pedals", "Tap", "Double tap", "Hold"],
                WpfTest.All<TabItem>(window).Select(t => t.Header));
        });
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void Save_WritesTheDevicesAndMappings()
    {
        WindowsOnly.Skip();
        using var temp = new TempActionsStore();
        temp.Store.Save(new ActionsConfig
        {
            Devices = [Desk],
            Mappings = [new EventActionMapping("Hydrate", [new WizTurnOnAction { DeviceId = Desk.Id }])],
        });
        var treadmill = new FakeTreadmill();
        WpfTest.Run(async () =>
        {
            var window = new ActionsSettingsWindow(temp.Store, new WizClient(), treadmill.Client);
            var combos = WpfTest.All<ComboBox>(window).Where(c => c.IsEditable).ToList();
            Assert.Single(combos).Text = "Lights";
            WpfTest.Click(window, "Add Mapping");

            WpfTest.Click(window, "Save");
            await WpfTest.WaitUntil(() => WpfTest.Texts(window).Any(t => t.StartsWith("Saved to")));
        });

        var saved = temp.Store.Load();
        Assert.Equal([Desk], saved.Devices);
        Assert.Equal(["Hydrate", "Lights"], saved.Mappings.Select(m => m.RewardTitle));
        var action = Assert.IsType<WizTurnOnAction>(Assert.Single(saved.Mappings[0].Actions));
        Assert.Equal(Desk.Id, action.DeviceId);
        Assert.Empty(saved.Mappings[1].Actions);
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void Save_KeepsThePedalsAndShortcuts()
    {
        WindowsOnly.Skip();
        using var temp = new TempActionsStore();
        var action = new WizTurnOnAction { DeviceId = Desk.Id };
        temp.Store.Save(new ActionsConfig
        {
            Devices = [Desk],
            Shortcuts = [new BCUKCompanion.Core.Shortcuts.ActionShortcut("Lights", "Ctrl+Alt+L", [action])],
            Pedals = [new BCUKCompanion.ExpiredMinotaur.FootPedal.Pedal { Name = "Left", DeviceId = "VID_1", Key = 66, Tap = [action] }],
            PedalDoubleTapMs = 250,
            PedalHoldMs = 600,
        });
        var treadmill = new FakeTreadmill();
        WpfTest.Run(async () =>
        {
            var window = new ActionsSettingsWindow(temp.Store, new WizClient(), treadmill.Client);

            WpfTest.Click(window, "Save");
            await WpfTest.WaitUntil(() => WpfTest.Texts(window).Any(t => t.StartsWith("Saved to")));
        });

        var saved = temp.Store.Load();
        var pedal = Assert.Single(saved.Pedals);
        Assert.Equal(("Left", "VID_1", 66), (pedal.Name, pedal.DeviceId, pedal.Key));
        Assert.Equal(Desk.Id, Assert.IsType<WizTurnOnAction>(Assert.Single(pedal.Tap)).DeviceId);
        var shortcut = Assert.Single(saved.Shortcuts);
        Assert.Equal(("Lights", "Ctrl+Alt+L"), (shortcut.Name, shortcut.Keys));
        Assert.Equal(Desk.Id, Assert.IsType<WizTurnOnAction>(Assert.Single(shortcut.Actions)).DeviceId);
        Assert.Equal((250, 600), (saved.PedalDoubleTapMs, saved.PedalHoldMs));
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void RemovingADevice_RemovesItsPedalActionsFromTheSavedConfig()
    {
        WindowsOnly.Skip();
        using var temp = new TempActionsStore();
        var action = new WizTurnOnAction { DeviceId = Desk.Id };
        temp.Store.Save(new ActionsConfig
        {
            Devices = [Desk],
            Pedals = [new BCUKCompanion.ExpiredMinotaur.FootPedal.Pedal { Tap = [action, new DelayAction()], Hold = [action] }],
        });
        var treadmill = new FakeTreadmill();
        WpfTest.Run(async () =>
        {
            var window = new ActionsSettingsWindow(temp.Store, new WizClient(), treadmill.Client);
            var tab = WpfTest.All<WizDevicesTab>(window).Single();
            var list = WpfTest.All<ListBox>(tab).Single();
            list.SelectedItem = list.Items[0];
            var questions = new List<string>();
            tab.ConfirmRemoval = question =>
            {
                questions.Add(question);
                return true;
            };

            WpfTest.Click(tab, "Remove");
            Assert.Equal([WizDeviceList.ConfirmRemoveMessage("Desk", 2)], questions);
            WpfTest.Click(window, "Save");
            await WpfTest.WaitUntil(() => WpfTest.Texts(window).Any(t => t.StartsWith("Saved to")));
        });

        var saved = temp.Store.Load();
        Assert.Empty(saved.Devices);
        var pedal = Assert.Single(saved.Pedals);
        Assert.IsType<DelayAction>(Assert.Single(pedal.Tap));
        Assert.Empty(pedal.Hold);
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void RenamingADevice_RedrawsThePedalActions()
    {
        WindowsOnly.Skip();
        using var temp = new TempActionsStore();
        temp.Store.Save(new ActionsConfig
        {
            Devices = [Desk],
            Pedals = [new BCUKCompanion.ExpiredMinotaur.FootPedal.Pedal { Tap = [new WizTurnOnAction { DeviceId = Desk.Id }] }],
        });
        var treadmill = new FakeTreadmill();
        WpfTest.Run(() =>
        {
            var window = new ActionsSettingsWindow(temp.Store, new WizClient(), treadmill.Client);
            var tab = WpfTest.All<BCUKCompanion.ExpiredMinotaur.FootPedal.UI.PedalsTab>(window).Single();
            var actions = WpfTest.All<ListBox>(tab).Last(list => list.Items.Count == 1 && $"{list.Items[0]}".Contains("TurnOn"));
            var devices = WpfTest.All<ListBox>(WpfTest.All<WizDevicesTab>(window).Single()).Single();

            // As the Devices tab does after a rename.
            ((System.Collections.ObjectModel.ObservableCollection<WizDevice>)devices.ItemsSource)[0] = Desk with { Name = "Shelf" };
            CallProtected(window, "RefreshDeviceLabels");

            Assert.Equal("Shelf: TurnOn", $"{actions.Items[0]}");
        });
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void CountActions_IncludesShortcutsAndRemovesNothing()
    {
        WindowsOnly.Skip();
        using var temp = new TempActionsStore();
        var action = new WizTurnOnAction { DeviceId = Desk.Id };
        temp.Store.Save(new ActionsConfig
        {
            Devices = [Desk],
            Mappings = [new EventActionMapping("Hydrate", [action])],
            Shortcuts = [new BCUKCompanion.Core.Shortcuts.ActionShortcut("Lights", "Ctrl+Alt+L", [action])],
        });
        var treadmill = new FakeTreadmill();
        WpfTest.Run(() =>
        {
            var window = new ActionsSettingsWindow(temp.Store, new WizClient(), treadmill.Client);
            var count = typeof(ActionsSettingsWindow).GetMethod("CountActions", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException("CountActions");
            Func<IEventAction, bool> all = _ => true;

            Assert.Equal(2, count.Invoke(window, [all]));
            Assert.Equal(2, count.Invoke(window, [all]));
        });
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void TheDevicesTab_ReportsInTheWindowsStatusLine()
    {
        WindowsOnly.Skip();
        using var temp = new TempActionsStore();
        var treadmill = new FakeTreadmill();
        WpfTest.Run(() =>
        {
            var window = new ActionsSettingsWindow(temp.Store, new WizClient(), treadmill.Client);

            WpfTest.Click(WpfTest.All<WizDevicesTab>(window).Single(), "Remove");

            Assert.Contains("Select a device to remove.", WpfTest.Texts(window));
        });
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void RemovingADevice_AsksWithTheNumberOfMappedActions()
    {
        WindowsOnly.Skip();
        using var temp = new TempActionsStore();
        temp.Store.Save(new ActionsConfig
        {
            Devices = [Desk],
            Mappings =
            [
                new EventActionMapping("Hydrate", [new WizTurnOnAction { DeviceId = Desk.Id }, new DelayAction()]),
                new EventActionMapping("Lights", [new WizTurnOffAction { DeviceId = Desk.Id }]),
            ],
        });
        var treadmill = new FakeTreadmill();
        WpfTest.Run(() =>
        {
            var window = new ActionsSettingsWindow(temp.Store, new WizClient(), treadmill.Client);
            var tab = WpfTest.All<WizDevicesTab>(window).Single();
            var list = WpfTest.All<ListBox>(tab).Single();
            list.SelectedItem = list.Items[0];
            var questions = new List<string>();
            tab.ConfirmRemoval = question =>
            {
                questions.Add(question);
                return true;
            };

            WpfTest.Click(tab, "Remove");

            Assert.Equal([WizDeviceList.ConfirmRemoveMessage("Desk", 2)], questions);
            Assert.Contains(WizDeviceList.RemovedMessage(2), WpfTest.Texts(window));
        });
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void OffersTheWizAndTreadmillEditors_OverBothContexts()
    {
        WindowsOnly.Skip();
        using var temp = new TempActionsStore();
        temp.Store.Save(new ActionsConfig { Devices = [Desk] });
        var treadmill = new FakeTreadmill();
        WpfTest.Run(() =>
        {
            var window = new ActionsSettingsWindow(temp.Store, new WizClient(), treadmill.Client);

            var editors = Assert.IsAssignableFrom<IEnumerable<BCUKCompanion.TrayApp.Actions.EventActionEditor>>(
                CallProtected(window, "CreateActionEditors")).ToList();
            Assert.Collection(editors, e => Assert.IsType<WizActionEditor>(e), e => Assert.IsType<TreadmillActionEditor>(e));

            var context = Assert.IsAssignableFrom<IEventActionContext>(CallProtected(window, "BuildContext"));
            Assert.Equal(Desk, Assert.IsType<WizActionContext>(context.GetService<WizActionContext>()).ResolveDevice(Desk.Id));
            Assert.Same(treadmill.Client, Assert.IsType<TreadmillActionContext>(context.GetService<TreadmillActionContext>()).Client);
            Assert.Equal("Desk: TurnOn", new WizTurnOnAction { DeviceId = Desk.Id }.Describe(context));
        });
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void Closing_StopsThePanelFollowingTheTreadmill()
    {
        WindowsOnly.Skip();
        using var temp = new TempActionsStore();
        var treadmill = new FakeTreadmill();
        WpfTest.Run(async () =>
        {
            var window = new ActionsSettingsWindow(temp.Store, new WizClient(), treadmill.Client) { ShowActivated = false };
            window.Show();
            window.Close();

            await treadmill.Client.ConnectAsync();
            await Task.Delay(100);

            Assert.DoesNotContain("Connected.", WpfTest.Texts(window));
        });
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void ADeviceThatMovesWhileOpen_ShowsItsNewAddress_AndSaveKeepsIt()
    {
        WindowsOnly.Skip();
        using var temp = new TempActionsStore();
        var mac = Desk with { MacAddress = "a8bb50112233" };
        temp.Store.Save(new ActionsConfig { Devices = [mac] });
        var treadmill = new FakeTreadmill();
        var relocator = new WizDeviceRelocator(
            (_, _) => new[] { new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", "a8bb50112233") }.ToAsyncEnumerable(),
            temp.Store);
        WpfTest.Run(async () =>
        {
            var window = new ActionsSettingsWindow(temp.Store, new WizClient(), treadmill.Client, new ActionsWindowOptions(Relocator: relocator));

            // An action outside the window finds the device at its new address.
            await Task.Run(() => relocator.RelocateAsync(mac, CancellationToken.None));
            await WpfTest.WaitUntil(() => WpfTest.Texts(window).Any(t => t.Contains("192.168.1.45")));

            WpfTest.Click(window, "Save");
            await WpfTest.WaitUntil(() => WpfTest.Texts(window).Any(t => t.StartsWith("Saved to")));
        });

        Assert.Equal("192.168.1.45", Assert.Single(temp.Store.Load().Devices).IpAddress);
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void ADeviceThatMovesAgainAfterAFailedWrite_IsSavedAtItsLatestAddress()
    {
        WindowsOnly.Skip();
        using var temp = new TempActionsStore();
        var mac = Desk with { MacAddress = "a8bb50112233" };
        temp.Store.Save(new ActionsConfig { Devices = [mac] });
        var treadmill = new FakeTreadmill();
        var address = "192.168.1.45";
        var relocator = new WizDeviceRelocator(
            (_, _) => new[] { new WizDiscoveredDevice(address, "ESP25_SHRGB_01", "a8bb50112233") }.ToAsyncEnumerable(),
            temp.Store);
        var blocker = temp.Store.ConfigFilePath + ".tmp";
        WpfTest.Run(async () =>
        {
            var window = new ActionsSettingsWindow(temp.Store, new WizClient(), treadmill.Client, new ActionsWindowOptions(Relocator: relocator));
            Directory.CreateDirectory(blocker); // Makes the save fail.
            await Task.Run(() => relocator.RelocateAsync(mac, CancellationToken.None));
            await WpfTest.WaitUntil(() => WpfTest.Texts(window).Any(t => t.Contains("192.168.1.45")));

            Directory.Delete(blocker);
            address = "192.168.1.46";
            await Task.Run(() => relocator.RelocateAsync(mac, CancellationToken.None));
            await WpfTest.WaitUntil(() => WpfTest.Texts(window).Any(t => t.Contains("192.168.1.46")));

            WpfTest.Click(window, "Save");
            await WpfTest.WaitUntil(() => WpfTest.Texts(window).Any(t => t.StartsWith("Saved to")));
        });

        Assert.Equal("192.168.1.46", Assert.Single(temp.Store.Load().Devices).IpAddress);
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void AfterClosing_AMoveNoLongerReachesTheWindow()
    {
        WindowsOnly.Skip();
        using var temp = new TempActionsStore();
        var mac = Desk with { MacAddress = "a8bb50112233" };
        temp.Store.Save(new ActionsConfig { Devices = [mac] });
        var treadmill = new FakeTreadmill();
        var relocator = new WizDeviceRelocator(
            (_, _) => new[] { new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", "a8bb50112233") }.ToAsyncEnumerable(),
            temp.Store);
        WpfTest.Run(async () =>
        {
            var window = new ActionsSettingsWindow(temp.Store, new WizClient(), treadmill.Client, new ActionsWindowOptions(Relocator: relocator)) { ShowActivated = false };
            window.Show();
            window.Close();

            await relocator.RelocateAsync(mac, CancellationToken.None);
            await Task.Delay(100);

            Assert.DoesNotContain(WpfTest.Texts(window), t => t.Contains("192.168.1.45"));
        });
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void AMoveThatDoesntApply_LeavesTheListAndStatusAlone()
    {
        WindowsOnly.Skip();
        using var temp = new TempActionsStore();
        temp.Store.Save(new ActionsConfig { Devices = [Desk] });
        var treadmill = new FakeTreadmill();
        WpfTest.Run(() =>
        {
            var window = new ActionsSettingsWindow(temp.Store, new WizClient(), treadmill.Client);

            // The window still has Desk at .20, so a move reported from another address doesn't apply.
            window.OnDeviceRelocated(new WizDeviceRelocated(Desk.Id, "192.168.1.77", "192.168.1.45"));

            Assert.DoesNotContain(WpfTest.Texts(window), t => t.Contains("192.168.1.45"));
            Assert.Equal([Desk], ((ActionsConfig)CallProtected(window, "BuildConfig")!).Devices);
        });
        treadmill.Client.Dispose();
    }
}
