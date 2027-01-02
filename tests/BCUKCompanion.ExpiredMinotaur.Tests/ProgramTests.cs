using System.Runtime.CompilerServices;
using BCUKCompanion.Core;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.Core.Tokens;
using BCUKCompanion.ExpiredMinotaur.Tests.FootPedal;
using BCUKCompanion.ExpiredMinotaur.Tests.Treadmill;
using BCUKCompanion.ExpiredMinotaur.Tests.Wiz;
using BCUKCompanion.ExpiredMinotaur.Treadmill.Actions;
using BCUKCompanion.ExpiredMinotaur.Wiz;
using BCUKCompanion.ExpiredMinotaur.Wiz.Actions;
using BCUKCompanion.TrayApp;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests;

public sealed class ProgramTests
{
    [Fact]
    public void CreateRegistry_RegistersEveryActionKind()
    {
        var registry = Program.CreateRegistry();

        // Core's own kinds (delay, loops, bot actions) come with every registry and change between Core
        // releases, so take them from an empty one rather than listing them here.
        var appKinds = new Dictionary<string, Type>
        {
            [WizTurnOnAction.ActionKind] = typeof(WizTurnOnAction),
            [WizTurnOffAction.ActionKind] = typeof(WizTurnOffAction),
            [WizToggleAction.ActionKind] = typeof(WizToggleAction),
            [WizSetBrightnessAction.ActionKind] = typeof(WizSetBrightnessAction),
            [WizSetColorAction.ActionKind] = typeof(WizSetColorAction),
            [WizSetColorTemperatureAction.ActionKind] = typeof(WizSetColorTemperatureAction),
            [WizFlashAction.ActionKind] = typeof(WizFlashAction),
            [WizSaveStateAction.ActionKind] = typeof(WizSaveStateAction),
            [WizRestoreStateAction.ActionKind] = typeof(WizRestoreStateAction),
            [TreadmillNudgeSpeedAction.ActionKind] = typeof(TreadmillNudgeSpeedAction),
        };
        Assert.Equal(
            new EventActionTypeRegistry().RegisteredKinds.Concat(appKinds).OrderBy(p => p.Key),
            registry.RegisteredKinds.OrderBy(p => p.Key));
    }

    [Fact]
    public void Permissions_CoverEventsAndEveryBotAction()
    {
        // RequiredPermission is fixed per type, so it can be read without the action's settings.
        var needed = new EventActionTypeRegistry().RegisteredKinds.Values
            .Where(type => type.IsSubclassOf(typeof(BotAction)))
            .Select(type => ((BotAction)RuntimeHelpers.GetUninitializedObject(type)).RequiredPermission)
            .ToList();

        Assert.NotEmpty(needed);
        Assert.Contains(ApiPermissions.CompanionEvents, AppPermissions.All);
        Assert.Contains(ApiPermissions.ClipsCreate, AppPermissions.All);
        Assert.Empty(needed.Except(AppPermissions.All));
    }

    [SkippableFact]
    public void CreateOptions_NamesThisAppsFolderAndRepo()
    {
        WindowsOnly.Skip();
        using var temp = new TempActionsStore();
        var treadmill = new FakeTreadmill();
        WpfTest.Run(() =>
        {
            var options = Program.CreateOptions(temp.Store, new WizClient(), treadmill.Client);

            Assert.Equal(Program.DataFolderName, options.DataFolderName);
            Assert.Same(AppPermissions.All, options.Permissions);
            Assert.NotNull(options.Updates);
            Assert.Equal(("Battle-Cattle", "BCUK-Companion-ExpiredMinotaur"), (options.Updates.RepoOwner, options.Updates.RepoName));
            Assert.NotNull(options.AdditionalMenuItems);
            Assert.Equal("Actions...", Assert.Single(options.AdditionalMenuItems).Text);
        });
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void CreateOptions_RunsPedalsThroughTheInputRunnerAndReloadsThemWithTheShortcuts()
    {
        WindowsOnly.Skip();
        using var temp = new TempActionsStore();
        var treadmill = new FakeTreadmill();
        var input = new FakeInput();
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var pedal = new BCUKCompanion.ExpiredMinotaur.FootPedal.Pedal
        {
            Name = "Left", DeviceId = "VID_1", Key = 66, Tap = [new DelayAction()],
        };
        temp.Store.Save(new ActionsConfig
        {
            Shortcuts = [new BCUKCompanion.Core.Shortcuts.ActionShortcut("Faster", "Ctrl+Alt+F", [])],
            Pedals = [pedal],
        });
        var ran = new List<string>();
        WpfTest.Run(() =>
        {
            using var pedals = new BCUKCompanion.ExpiredMinotaur.FootPedal.PedalService(() => input, time);
            var options = Program.CreateOptions(temp.Store, new WizClient(), treadmill.Client, pedals: pedals);
            void Press()
            {
                input.Press(new BCUKCompanion.ExpiredMinotaur.FootPedal.KeyChange("VID_1", 66, true));
                input.Press(new BCUKCompanion.ExpiredMinotaur.FootPedal.KeyChange("VID_1", 66, false));
            }

            Assert.NotNull(options.OnInputRunnerReady);
            options.OnInputRunnerReady((name, _) =>
            {
                ran.Add(name);
                return Task.CompletedTask;
            });
            Press();

            temp.Store.Save(temp.Store.Load() with { Pedals = [pedal with { Name = "Right" }] });
            Assert.NotNull(options.LoadShortcuts);
            Assert.Equal("Faster", Assert.Single(options.LoadShortcuts()).Name);
            Press();
        });

        Assert.Equal(["Left (tap)", "Right (tap)"], ran);
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void CreateOptions_HandsTheTrayBalloonToTheTreadmillAutoReconnect()
    {
        WindowsOnly.Skip();
        using var temp = new TempActionsStore();
        var treadmill = new FakeTreadmill();
        string memoryFile = Path.Combine(Path.GetTempPath(), $"bcuk-treadmill-{Guid.NewGuid():N}");
        using var auto = new BCUKCompanion.ExpiredMinotaur.Treadmill.TreadmillAutoReconnect(
            new BCUKCompanion.ExpiredMinotaur.Treadmill.TreadmillReconnector(_ => Task.FromResult(false), TimeProvider.System), memoryFile);
        WpfTest.Run(() =>
        {
            var options = Program.CreateOptions(temp.Store, new WizClient(), treadmill.Client, auto);
            Action<string, string> show = (_, _) => { };

            Assert.NotNull(options.OnTrayIconReady);
            options.OnTrayIconReady(show);

            Assert.Same(show, auto.ShowBalloon);
        });
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void CreateOptions_DispatchesEventsToTheSavedMappings()
    {
        WindowsOnly.Skip();
        using var temp = new TempActionsStore();
        using var fake = new FakeWizDevice((_, _) => """{"result":{"success":true}}""");
        var treadmill = new FakeTreadmill();
        var device = new WizDevice(Guid.NewGuid(), "Desk", fake.IpAddress, WizDeviceType.Light, true, true, true);
        temp.Store.Save(new ActionsConfig
        {
            Devices = [device],
            Mappings = [new EventActionMapping("Lights", [new WizTurnOnAction { DeviceId = device.Id }])],
        });
        EventDispatchResult? result = null;
        EventDispatchResult? afterSave = null;
        var requestsBeforeSave = 0;

        WpfTest.Run(async () =>
        {
            var options = Program.CreateOptions(temp.Store, fake.CreateClient(), treadmill.Client);
            Assert.NotNull(options.CreateEventActionDispatcher);
            result = await options.CreateEventActionDispatcher().DispatchAsync("Lights");
            requestsBeforeSave = fake.Requests.Count;

            // Each dispatcher loads the mappings saved by then, not the ones there when the options were built.
            temp.Store.Save(new ActionsConfig
            {
                Devices = [device],
                Mappings = [new EventActionMapping("Lights", [new WizTurnOffAction { DeviceId = device.Id }])],
            });
            afterSave = await options.CreateEventActionDispatcher().DispatchAsync("Lights");
        });

        Assert.NotNull(result);
        Assert.True(result.AllSucceeded);
        Assert.NotNull(afterSave);
        Assert.True(afterSave.AllSucceeded);
        // WizClient resends until a reply arrives, so a slow first reply can mean more than one request.
        var requests = fake.Requests.ToList();
        Assert.NotEmpty(requests.Take(requestsBeforeSave));
        Assert.All(requests.Take(requestsBeforeSave), r => Assert.Equal("""{"method":"setPilot","params":{"state":true}}""", r));
        // A late resend of the first command can still arrive after the count, so check only that the
        // second dispatch sent the changed action, and that it was the last thing sent.
        Assert.Equal("""{"method":"setPilot","params":{"state":false}}""", requests[^1]);
        Assert.Contains("""{"method":"setPilot","params":{"state":false}}""", requests.Skip(requestsBeforeSave));
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void CreateOptions_ActionsMenuItemOpensTheActionsWindow()
    {
        WindowsOnly.Skip();
        using var temp = new TempActionsStore();
        var treadmill = new FakeTreadmill();
        WpfTest.Run(() =>
        {
            var options = Program.CreateOptions(temp.Store, new WizClient(), treadmill.Client);
            Assert.NotNull(options.OnClientReady);
            options.OnClientReady(new CompanionClient(new Uri("https://bot.example"), new MemoryTokenStore()));

            Assert.NotNull(options.AdditionalMenuItems);
            var item = Assert.Single(options.AdditionalMenuItems);
            item.OnClick();
            var opened = Assert.Single(OpenActionsWindows());
            Assert.True(opened.IsVisible);

            item.OnClick(); // activates the open window rather than opening another
            Assert.Same(opened, Assert.Single(OpenActionsWindows()));
            opened.Close();

            item.OnClick(); // a closed window is replaced by a new one
            var reopened = Assert.Single(OpenActionsWindows());
            Assert.NotSame(opened, reopened);
            Assert.True(reopened.IsVisible);
            reopened.Close();
        });
        treadmill.Client.Dispose();
    }

    private static List<ActionsSettingsWindow> OpenActionsWindows() =>
        System.Windows.PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>()
            .Select(source => source.RootVisual).OfType<ActionsSettingsWindow>().ToList();

    [SkippableFact]
    public void Main_RunsTheTrayAppWithThisAppsOptions()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var previous = Program.RunTrayApp;
            CompanionTrayAppOptions? ran = null;
            Program.RunTrayApp = options => ran = options;
            try
            {
                Program.Main();
            }
            finally
            {
                Program.RunTrayApp = previous;
            }

            Assert.NotNull(ran);
            Assert.Equal(Program.DataFolderName, ran.DataFolderName);
        });
    }

    private sealed class MemoryTokenStore : ITokenStore
    {
        private string? token;

        public string? Load() => token;

        public void Save(string newToken) => token = newToken;

        public void Clear() => token = null;
    }
}
