using BCUKCompanion.Core.Actions;
using BCUKCompanion.Core.Shortcuts;
using BCUKCompanion.ExpiredMinotaur.FootPedal;
using BCUKCompanion.ExpiredMinotaur.Treadmill.Actions;
using BCUKCompanion.ExpiredMinotaur.Wiz.Actions;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.FootPedal;

public sealed class PedalConfigTests : IDisposable
{
    private readonly TempActionsStore temp = new();

    public void Dispose() => temp.Dispose();

    [Fact]
    public void Pedals_and_shortcuts_survive_saving_and_loading()
    {
        var device = Guid.NewGuid();
        temp.Store.Save(new ActionsConfig
        {
            Pedals = [new Pedal { Name = "Left", DeviceId = "VID_1", Key = 66, Hold = [new WizTurnOnAction { DeviceId = device }] }],
            Shortcuts = [new ActionShortcut("Faster", "Ctrl+Alt+F", [new TreadmillNudgeSpeedAction { DeltaKmh = 1 }])],
            PedalDoubleTapMs = 250,
            PedalHoldMs = 600,
        });

        var loaded = temp.Store.Load();

        var pedal = Assert.Single(loaded.Pedals);
        Assert.Equal(("Left", "VID_1", 66), (pedal.Name, pedal.DeviceId, pedal.Key));
        Assert.Equal(device, Assert.IsType<WizTurnOnAction>(Assert.Single(pedal.Hold)).DeviceId);
        Assert.IsType<TreadmillNudgeSpeedAction>(Assert.Single(Assert.Single(loaded.Shortcuts).Actions));
        Assert.Equal((250, 600), (loaded.PedalDoubleTapMs, loaded.PedalHoldMs));
    }

    [Fact]
    public void An_older_config_loads_with_no_pedals_and_the_default_times()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(temp.Store.ConfigFilePath)!);
        File.WriteAllText(temp.Store.ConfigFilePath, """{ "Devices": [], "Mappings": [] }""");

        var loaded = temp.Store.Load();

        Assert.Empty(loaded.Pedals);
        Assert.Empty(loaded.Shortcuts);
        Assert.Equal((300, 500), (loaded.PedalDoubleTapMs, loaded.PedalHoldMs));
    }

    [Fact]
    public void Nulls_in_a_hand_edited_pedal_are_treated_as_empty()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(temp.Store.ConfigFilePath)!);
        File.WriteAllText(
            temp.Store.ConfigFilePath,
            """{ "Pedals": [ { "Name": null, "DeviceId": null, "Tap": null, "DoubleTap": null, "Hold": null } ] }""");

        var pedal = Assert.Single(temp.Store.Load().Pedals);

        Assert.Equal(("Pedal", string.Empty), (pedal.Name, pedal.DeviceId));
        Assert.All(Enum.GetValues<PedalGesture>(), gesture => Assert.Empty(pedal.ActionsFor(gesture)));
    }

    [Fact]
    public void Null_pedal_and_shortcut_lists_are_treated_as_empty()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(temp.Store.ConfigFilePath)!);
        File.WriteAllText(temp.Store.ConfigFilePath, """{ "Pedals": null, "Shortcuts": null }""");

        var loaded = temp.Store.Load();

        Assert.Empty(loaded.Pedals);
        Assert.Empty(loaded.Shortcuts);
    }

    [Fact]
    public void Wiz_actions_on_one_light_and_treadmill_actions_declare_their_device()
    {
        var device = Guid.NewGuid();
        var context = new EmptyActionContext();

        Assert.Equal(
            new WizTurnOnAction { DeviceId = device }.GetDeviceKeys(context),
            new WizFlashAction { DeviceId = device }.GetDeviceKeys(context));
        Assert.NotEqual(
            new WizTurnOnAction { DeviceId = device }.GetDeviceKeys(context),
            new WizTurnOnAction { DeviceId = Guid.NewGuid() }.GetDeviceKeys(context));
        Assert.Equal(["treadmill"], new TreadmillNudgeSpeedAction().GetDeviceKeys(context));
    }
}
