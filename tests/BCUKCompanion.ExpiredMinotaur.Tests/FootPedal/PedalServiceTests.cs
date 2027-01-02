using System.ComponentModel;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.ExpiredMinotaur.FootPedal;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.FootPedal;

public sealed class PedalServiceTests
{
    private const string Device = "VID_3553&PID_B001&MI_00";
    private readonly FakeInput input = new();
    private readonly FakeTimeProvider time = new();
    private readonly List<string> ran = [];
    private readonly List<string> balloons = [];
    private int created;

    private PedalService Start(params Pedal[] pedals) => Start(() => new ActionsConfig { Pedals = [.. pedals] });

    private PedalService Start(Func<ActionsConfig> load)
    {
        var service = new PedalService(
            () =>
            {
                created++;
                return input;
            },
            time);
        service.Start(
            load,
            (name, actions) =>
            {
                ran.Add($"{name} x{actions.Count}");
                return Task.CompletedTask;
            },
            (title, text) => balloons.Add($"{title}: {text}"));
        return service;
    }

    private static Pedal Left() => new()
    {
        Name = "Left",
        DeviceId = Device,
        Key = 66,
        Tap = [new DelayAction()],
        DoubleTap = [new DelayAction(), new DelayAction()],
        Hold = [new DelayAction()],
    };

    private void Press(bool down) => input.Press(new KeyChange(Device, 66, down));

    private void Wait(int milliseconds) => time.Advance(TimeSpan.FromMilliseconds(milliseconds));

    [Fact]
    public void A_tap_runs_once_the_double_tap_time_passes()
    {
        using var service = Start(Left());
        Press(true);
        Press(false);
        Wait(299);
        Assert.Empty(ran);
        Wait(1);
        Assert.Equal(["Left (tap) x1"], ran);
    }

    [Fact]
    public void Holding_runs_while_still_down()
    {
        using var service = Start(Left());
        Press(true);
        Wait(500);
        Assert.Equal(["Left (hold) x1"], ran);
    }

    [Fact]
    public void A_double_tap_runs_its_actions()
    {
        using var service = Start(Left());
        Press(true);
        Press(false);
        Press(true);
        Assert.Equal(["Left (double tap) x2"], ran);
    }

    [Fact]
    public void Unplugging_drops_the_press_in_progress()
    {
        using var service = Start(Left());
        Press(true);
        input.Remove(0);
        Wait(1000);
        Assert.Empty(ran);
    }

    [Fact]
    public void Unplugging_another_device_keeps_a_pending_tap()
    {
        using var service = Start(Left());
        Press(true);
        Press(false);
        input.Remove(7);
        Wait(300);
        Assert.Equal(["Left (tap) x1"], ran);
    }

    [Fact]
    public void A_keyboard_arriving_keeps_a_pending_tap()
    {
        using var service = Start(Left());
        var reports = new RawKeyboardReports(_ => string.Empty);
        Press(true);
        Press(false);

        // As RawKeyboardInput forwards a device change: only one that reports a removal reaches the listener.
        if (reports.DeviceChanged(1, 7))
        {
            input.Remove(0);
        }

        Wait(300);
        Assert.Equal(["Left (tap) x1"], ran);
    }

    [Fact]
    public void Reloading_swaps_in_the_saved_pedals_and_drops_the_press_in_progress()
    {
        var config = new ActionsConfig { Pedals = [Left()] };
        using var service = Start(() => config);
        Press(true);
        config = new ActionsConfig { Pedals = [Left() with { Name = "Right" }] };
        service.Reload();
        Wait(1000);
        Assert.Empty(ran);
        Press(false);
        Press(true);
        Wait(500);
        Assert.Equal(["Right (hold) x1"], ran);
    }

    [Fact]
    public void A_key_held_over_a_reload_does_not_run_again_until_released()
    {
        using var service = Start(Left() with { DoubleTap = [], Hold = [] });
        Press(true);
        service.Reload();
        Press(true);
        Press(false);
        Assert.Equal(["Left (tap) x1"], ran);
        Press(true);
        Assert.Equal(["Left (tap) x1", "Left (tap) x1"], ran);
    }

    [Fact]
    public void Unplugging_forgets_a_key_ignored_since_a_reload()
    {
        using var service = Start(Left() with { DoubleTap = [], Hold = [] });
        Press(true);
        service.Reload();
        input.Remove(0);
        Press(true);
        Assert.Equal(["Left (tap) x1", "Left (tap) x1"], ran);
    }

    [Fact]
    public void Reloading_keeps_the_keyboard_registration()
    {
        using var service = Start(Left());
        service.Reload();
        Assert.Equal(1, created);
        Assert.False(input.Disposed);
    }

    [Fact]
    public void Removing_every_pedal_closes_the_input()
    {
        var config = new ActionsConfig { Pedals = [Left()] };
        using var service = Start(() => config);
        config = new ActionsConfig();
        service.Reload();
        Assert.True(input.Disposed);
    }

    [Fact]
    public void A_reload_that_cannot_read_the_config_stops_the_old_pedals()
    {
        var fail = false;
        using var service = Start(() => fail ? throw new IOException("in use") : new ActionsConfig { Pedals = [Left()] });
        fail = true;
        service.Reload();
        Assert.True(input.Disposed);
        Assert.Equal(["Foot pedal not working: in use"], balloons);
    }

    [Fact]
    public void Reloading_before_starting_does_nothing()
    {
        using var service = new PedalService(() => throw new InvalidOperationException(), time);
        service.Reload();
    }

    [Fact]
    public void Detecting_borrows_the_running_input_and_pauses_the_pedals_until_it_ends()
    {
        using var service = Start(Left() with { DoubleTap = [], Hold = [] });
        var detected = new List<KeyChange>();

        var first = service.Detect(_ => { });
        var detection = service.Detect(detected.Add);
        service.Reload();
        Press(true);
        Press(false);

        Assert.Equal(1, created);
        Assert.False(input.Disposed);
        Assert.Empty(ran);
        Assert.Single(detected);

        detection.Dispose();
        first.Dispose();
        Press(true);
        Press(false);
        Assert.Equal(["Left (tap) x1"], ran);
    }

    [Fact]
    public void A_key_held_when_detection_starts_is_not_detected()
    {
        using var service = Start(Left());
        var detected = new List<KeyChange>();
        Press(true);

        using var detection = service.Detect(detected.Add);
        Press(true);
        Press(false);
        Assert.Empty(detected);

        Press(true);
        Press(false);
        Assert.Single(detected);
    }

    [Fact]
    public void A_pedal_held_when_detection_is_cancelled_runs_nothing_until_released()
    {
        using var service = Start(Left() with { DoubleTap = [], Hold = [] });
        var detection = service.Detect(_ => { });
        Press(true);

        detection.Dispose();
        Press(true);
        Press(false);
        Assert.Empty(ran);

        Press(true);
        Press(false);
        Assert.Equal(["Left (tap) x1"], ran);
    }

    [Fact]
    public void Without_saved_pedals_detection_reads_the_keyboards_only_while_it_lasts()
    {
        using var service = Start();
        var detection = service.Detect(_ => { });
        Assert.Equal(1, created);

        detection.Dispose();

        Assert.True(input.Disposed);
    }

    [Fact]
    public void A_borrowed_detection_hears_of_unplugged_devices()
    {
        using var service = Start(Left());
        var detected = new List<KeyChange>();
        using var detection = service.Detect(detected.Add);
        Press(true);

        input.Remove(0);
        Press(false);

        Assert.Empty(detected);
    }

    [Fact]
    public void A_refused_detection_throws()
    {
        using var service = new PedalService(() => throw new Win32Exception("refused"), time);

        Assert.Throws<Win32Exception>(() => service.Detect(_ => { }));
    }

    [Fact]
    public void Disposing_while_detecting_does_not_restart_the_pedals()
    {
        var service = Start(Left());
        service.Detect(_ => { });

        service.Dispose();

        Assert.Equal(1, created);
        Assert.True(input.Disposed);
    }

    [Fact]
    public void Disposing_stops_listening_and_closes_the_input()
    {
        var service = Start(Left());
        Press(true);
        service.Dispose();
        Wait(1000);
        Press(false);
        Assert.Empty(ran);
        Assert.True(input.Disposed);
    }

    [Fact]
    public void Without_pedals_the_keyboards_are_not_read()
    {
        using var service = Start();
        Assert.Equal(0, created);
    }

    [Fact]
    public void A_refused_registration_is_shown_rather_than_thrown()
    {
        using var service = new PedalService(() => throw new Win32Exception("refused"), time);
        service.Start(
            () => new ActionsConfig { Pedals = [Left()] },
            (_, _) => Task.CompletedTask,
            (title, text) => balloons.Add($"{title}: {text}"));
        Assert.Equal(["Foot pedal not working: refused"], balloons);
    }

    [Fact]
    public void A_config_that_cannot_be_read_is_shown_rather_than_thrown()
    {
        using var service = Start(() => throw new IOException("in use"));
        Assert.Equal(["Foot pedal not working: in use"], balloons);
    }
}
