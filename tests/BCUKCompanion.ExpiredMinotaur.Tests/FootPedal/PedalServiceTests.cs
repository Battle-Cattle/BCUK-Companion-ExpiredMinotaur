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
        input.ChangeDevices();
        Wait(1000);
        Assert.Empty(ran);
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

    private sealed class FakeInput : IPedalInput
    {
        public event Action<KeyChange>? KeyChanged;

        public event Action? DevicesChanged;

        public bool Disposed { get; private set; }

        public void Press(KeyChange change) => KeyChanged?.Invoke(change);

        public void ChangeDevices() => DevicesChanged?.Invoke();

        public void Dispose() => Disposed = true;
    }
}
