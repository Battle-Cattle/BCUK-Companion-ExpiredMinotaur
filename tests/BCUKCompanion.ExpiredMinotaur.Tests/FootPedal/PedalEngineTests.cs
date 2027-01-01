using BCUKCompanion.Core.Actions;
using BCUKCompanion.ExpiredMinotaur.FootPedal;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.FootPedal;

public sealed class PedalEngineTests
{
    private const string Device = "VID_3553&PID_B001&MI_00";
    private readonly List<PedalGesture> ran = [];
    private PedalEngine engine = new([], 300, 500);

    private void Setup(bool tap = true, bool dbl = false, bool hold = false)
    {
        static List<IEventAction> Act(bool on) => on ? [new DelayAction()] : [];
        engine = new PedalEngine(
            [new Pedal { DeviceId = Device, Key = 66, Tap = Act(tap), DoubleTap = Act(dbl), Hold = Act(hold) }], 300, 500);
        engine.GestureDue += (_, gesture) => ran.Add(gesture);
    }

    private void Down(long at) => engine.OnKey(new KeyChange(Device, 66, true), at);

    private void Up(long at) => engine.OnKey(new KeyChange(Device, 66, false), at);

    [Fact]
    public void Tap_alone_is_instant_and_ignores_auto_repeat()
    {
        Setup();
        Down(0);
        Down(500);
        Down(530);
        Assert.Equal([PedalGesture.Tap], ran);
        Up(600);
        Down(700);
        Assert.Equal([PedalGesture.Tap, PedalGesture.Tap], ran);
    }

    [Fact]
    public void Hold_fires_while_held_and_suppresses_tap()
    {
        Setup(hold: true);
        Down(0);
        engine.Tick(499);
        Assert.Empty(ran);
        engine.Tick(500);
        Down(510);
        Up(900);
        Assert.Equal([PedalGesture.Hold], ran);
    }

    [Fact]
    public void Short_press_with_hold_taps_on_release()
    {
        Setup(hold: true);
        Down(0);
        Up(100);
        Assert.Equal([PedalGesture.Tap], ran);
        Assert.Null(engine.NextDeadline);
    }

    [Fact]
    public void Release_that_beats_a_late_timer_still_counts_as_hold()
    {
        Setup(hold: true);
        Down(0);
        Up(700);
        Down(1000);
        Up(1100);
        Assert.Equal([PedalGesture.Hold, PedalGesture.Tap], ran);
    }

    [Fact]
    public void Double_tap_fires_once_and_not_as_taps()
    {
        Setup(dbl: true, hold: true);
        Down(0);
        Up(80);
        Down(200);
        Up(1200);
        engine.Tick(5000);
        Assert.Equal([PedalGesture.DoubleTap], ran);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Extra_quick_taps_after_a_double_tap_are_ignored(int taps)
    {
        Setup(dbl: true, hold: true);
        for (var i = 0; i < taps; i++)
        {
            Down(i * 200);
            Up((i * 200) + 80);
        }

        engine.Tick(5000);
        Assert.Equal([PedalGesture.DoubleTap], ran);
    }

    [Fact]
    public void Normal_taps_work_again_after_a_short_pause()
    {
        Setup(dbl: true);
        Down(0);
        Up(80);
        Down(200);
        Up(280);
        Down(600);
        Up(680);
        engine.Tick(980);
        Assert.Equal([PedalGesture.DoubleTap, PedalGesture.Tap], ran);
    }

    [Fact]
    public void Single_tap_waits_for_the_double_tap_window()
    {
        Setup(dbl: true);
        Down(0);
        Up(80);
        engine.Tick(379);
        Assert.Empty(ran);
        engine.Tick(380);
        Assert.Equal([PedalGesture.Tap], ran);
    }

    [Fact]
    public void Slow_second_press_is_two_taps_even_if_the_timer_is_late()
    {
        Setup(dbl: true);
        Down(0);
        Up(80);
        Down(600);
        Up(680);
        engine.Tick(980);
        Assert.Equal([PedalGesture.Tap, PedalGesture.Tap], ran);
    }

    [Fact]
    public void A_press_with_nothing_assigned_to_its_gesture_runs_nothing()
    {
        Setup(tap: false, hold: true);
        Down(0);
        Up(100);
        Assert.Empty(ran);
    }

    [Fact]
    public void Only_the_pedals_own_device_and_key_count()
    {
        Setup();
        engine.OnKey(new KeyChange("VID_046D&PID_C31C&MI_00", 66, true), 0);
        engine.OnKey(new KeyChange(Device, 67, true), 0);
        Assert.Empty(ran);
        engine.OnKey(new KeyChange(Device.ToLowerInvariant(), 66, true), 0);
        Assert.Single(ran);
    }

    [Fact]
    public void Unplugging_mid_press_does_not_lose_the_next_press()
    {
        Setup();
        Down(0);
        engine.Remove(0);
        Down(1000);
        Assert.Equal(2, ran.Count);
    }

    [Fact]
    public void Two_units_of_one_model_are_timed_apart()
    {
        Setup(dbl: true);
        engine.OnKey(new KeyChange(Device, 66, true, 1), 0);
        engine.OnKey(new KeyChange(Device, 66, false, 1), 50);
        engine.OnKey(new KeyChange(Device, 66, true, 2), 100);
        engine.OnKey(new KeyChange(Device, 66, false, 2), 150);
        engine.Tick(1000);
        Assert.Equal([PedalGesture.Tap, PedalGesture.Tap], ran);
    }

    [Fact]
    public void An_unidentified_device_never_matches_even_a_pedal_without_an_id()
    {
        engine = new PedalEngine([new Pedal { Key = 66, Tap = [new DelayAction()] }], 300, 500);
        engine.GestureDue += (_, gesture) => ran.Add(gesture);
        engine.OnKey(new KeyChange(string.Empty, 66, true), 0);
        Assert.Empty(ran);
    }
}
