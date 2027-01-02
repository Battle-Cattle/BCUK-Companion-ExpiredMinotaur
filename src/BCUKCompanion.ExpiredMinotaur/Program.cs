using System.IO;
using BCUKCompanion.Core;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.ExpiredMinotaur.FootPedal;
using BCUKCompanion.ExpiredMinotaur.Treadmill;
using BCUKCompanion.ExpiredMinotaur.Treadmill.Actions;
using BCUKCompanion.ExpiredMinotaur.Wiz;
using BCUKCompanion.ExpiredMinotaur.Wiz.Actions;
using BCUKCompanion.TrayApp;
using BCUKCompanion.TrayApp.Updates;

namespace BCUKCompanion.ExpiredMinotaur;

/// <summary>The app's entry point.</summary>
internal static class Program
{
    /// <summary>
    /// The folder (under the user's profile) for this app's settings and tokens, also used for its
    /// single-instance lock and startup entry. Unique to this app, so it never collides with another
    /// companion app on the same Windows account.
    /// </summary>
    internal const string DataFolderName = "BCUKCompanion.ExpiredMinotaur";

    /// <summary>
    /// Registers this app's actions (WiZ lights, treadmill), keeps the treadmill reconnecting
    /// after drops, and runs the shared companion tray app,
    /// dispatching bot events — reward redemptions and advanced commands — to the mapped actions.
    /// </summary>
    [STAThread]
    internal static void Main()
    {
        var store = new ActionsConfigStore(DataFolderName, CreateRegistry());
        var wizClient = new WizClient();
        using var treadmillClient = new TreadmillClient(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), DataFolderName, "treadmill-device"));
        using var treadmillAutoReconnect = TreadmillAutoReconnect.Create(
            treadmillClient,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), DataFolderName, "treadmill-autoconnect"),
            TimeProvider.System);

        using var pedals = new PedalService(() => new RawKeyboardInput(), TimeProvider.System);

        RunTrayApp(CreateOptions(store, wizClient, treadmillClient, treadmillAutoReconnect, pedals));
        StopEffects(wizClient);
    }

    /// <summary>
    /// Ends any WiZ effect still playing when the app exits, waiting a little for each device to get its final
    /// state rather than leaving it mid-effect.
    /// </summary>
    /// <param name="wizClient">The client the effects play through.</param>
    internal static void StopEffects(WizClient wizClient) =>
        // Safe to block: the runner doesn't come back to this thread.
        wizClient.Effects.StopAllAsync().Wait(TimeSpan.FromSeconds(5));

    /// <summary>Runs the shared tray app until the user exits it; tests replace it to see the options without starting WPF.</summary>
    internal static Action<CompanionTrayAppOptions> RunTrayApp { get; set; } = CompanionTrayApplication.Run;

    /// <summary>Registers every action kind this app's actions-config.json can hold.</summary>
    /// <returns>A registry with the WiZ and treadmill action kinds.</returns>
    internal static EventActionTypeRegistry CreateRegistry()
    {
        var registry = new EventActionTypeRegistry();
        registry.Register<WizTurnOnAction>(WizTurnOnAction.ActionKind);
        registry.Register<WizTurnOffAction>(WizTurnOffAction.ActionKind);
        registry.Register<WizToggleAction>(WizToggleAction.ActionKind);
        registry.Register<WizSetBrightnessAction>(WizSetBrightnessAction.ActionKind);
        registry.Register<WizSetColorAction>(WizSetColorAction.ActionKind);
        registry.Register<WizSetColorTemperatureAction>(WizSetColorTemperatureAction.ActionKind);
        registry.Register<WizFlashAction>(WizFlashAction.ActionKind);
        registry.Register<WizSaveStateAction>(WizSaveStateAction.ActionKind);
        registry.Register<WizRestoreStateAction>(WizRestoreStateAction.ActionKind);
        registry.Register<TreadmillNudgeSpeedAction>(TreadmillNudgeSpeedAction.ActionKind);
        return registry;
    }

    /// <summary>The shared tray app's options for this app: its data folder, updates, action dispatch and "Actions..." menu item.</summary>
    /// <param name="store">Loads the saved devices and mappings for each event, and backs the Actions window.</param>
    /// <param name="wizClient">The client WiZ actions send their commands through.</param>
    /// <param name="treadmillClient">The treadmill connection treadmill actions nudge.</param>
    /// <param name="treadmillAutoReconnect">Reconnects the treadmill after a drop and at launch, with balloons through the tray icon; null for none.</param>
    /// <param name="pedals">Runs the saved foot pedals' actions; null for none.</param>
    /// <returns>The options to pass to <see cref="CompanionTrayApplication.Run"/>.</returns>
    internal static CompanionTrayAppOptions CreateOptions(
        ActionsConfigStore store, WizClient wizClient, TreadmillClient treadmillClient,
        TreadmillAutoReconnect? treadmillAutoReconnect = null, PedalService? pedals = null)
    {
        // Set via OnClientReady once the tray shell creates (or recreates, on a bot-host
        // change) its CompanionClient. Settings windows read this through a Func so they
        // always see the current instance, even one created after the window itself.
        CompanionClient? companionClient = null;

        // Kept from OnTrayIconReady, which the shell calls before it hands over the input runner.
        Action<string, string>? balloon = null;

        // Finds a WiZ device again by MAC address when it stops answering at its saved IP.
        var relocator = new WizDeviceRelocator((window, ct) => wizClient.DiscoverAsync(window, ct), store);

        return new CompanionTrayAppOptions
        {
            DataFolderName = DataFolderName,
            Permissions = AppPermissions.All,
            OnClientReady = readyClient => companionClient = readyClient,
            // Once balloons can show, reconnect the treadmill if it was connected when the app last ran.
            OnTrayIconReady = showBalloon =>
            {
                balloon = showBalloon;
                if (treadmillAutoReconnect is not null)
                {
                    treadmillAutoReconnect.ShowBalloon = showBalloon;
                    treadmillAutoReconnect.StartAtLaunch();
                }
            },
            // Keyboard shortcuts. The shell reads them again after every save from Actions..., which is
            // also when the pedals have to pick up what was saved.
            LoadShortcuts = () =>
            {
                pedals?.Reload();
                return store.Load().Shortcuts;
            },
            // Foot pedals run their actions the same way shortcuts do.
            OnInputRunnerReady = run => pedals?.Start(store.Load, run, (title, text) => balloon?.Invoke(title, text)),
            // Installs any newer GitHub release in the background, restarting the app, and adds
            // a "Check for updates..." tray menu item.
            Updates = new CompanionUpdateOptions
            {
                RepoOwner = "Battle-Cattle",
                RepoName = "BCUK-Companion-ExpiredMinotaur",
            },
            // The shell runs every redemption's and advanced command's mapped actions with this,
            // reports failures as balloons, and acknowledges advanced commands from the result.
            // Built per event so it always sees the latest saved mappings and devices.
            CreateEventActionDispatcher = () =>
            {
                var config = store.Load();
                return new EventActionDispatcher(
                    () => config.Mappings,
                    () => new CompositeEventActionContext(
                        new WizActionContext(wizClient, config.Devices, relocator),
                        new TreadmillActionContext(treadmillClient)));
            },
            AdditionalMenuItems = new[]
            {
                SingletonWindowMenuItem.Create("Actions...",
                    () => new ActionsSettingsWindow(
                        store, wizClient, treadmillClient, new ActionsWindowOptions(() => companionClient, relocator, pedals))),
            },
        };
    }
}
