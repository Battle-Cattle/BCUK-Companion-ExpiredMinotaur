using BCUKCompanion.Core.Actions;
using BCUKCompanion.ExpiredMinotaur.FootPedal;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.FootPedal;

public sealed class PedalDraftTests
{
    [Fact]
    public void A_saved_pedal_round_trips_with_the_same_action_lists()
    {
        var saved = new Pedal { Name = "Left", DeviceId = "VID_1", Key = 66, Tap = [new DelayAction()] };
        var draft = new PedalDraft(saved);

        var pedal = draft.ToPedal();

        Assert.Equal(("Left", "VID_1", 66), (pedal.Name, pedal.DeviceId, pedal.Key));
        Assert.Same(saved.Tap, pedal.Tap);
        Assert.Same(saved.DoubleTap, draft.ActionsFor(PedalGesture.DoubleTap));
        Assert.Same(saved.Hold, draft.ActionsFor(PedalGesture.Hold));
        Assert.Same(saved.Tap, draft.ActionsFor(PedalGesture.Tap));
        Assert.Equal("Left", draft.ToString());
    }

    [Theory]
    [InlineData("  ", "Pedal")]
    [InlineData(" Left ", "Left")]
    public void The_saved_name_is_trimmed_and_never_blank(string typed, string saved) =>
        Assert.Equal(saved, new PedalDraft(typed).ToPedal().Name);

    [Fact]
    public void The_next_name_skips_those_in_use() =>
        Assert.Equal("Pedal 2", PedalDraft.NextName([new PedalDraft("pedal 1"), new PedalDraft("Pedal 3")]));

    [Fact]
    public void Pedals_share_a_key_only_when_model_and_key_match()
    {
        var first = new PedalDraft("a") { DeviceId = "VID_1", Key = 66 };

        Assert.True(first.SharesKeyWith(new PedalDraft("b") { DeviceId = "vid_1", Key = 66 }));
        Assert.False(first.SharesKeyWith(new PedalDraft("b") { DeviceId = "VID_1", Key = 67 }));
        Assert.False(first.SharesKeyWith(new PedalDraft("b") { DeviceId = "VID_2", Key = 66 }));
        Assert.False(new PedalDraft("a").SharesKeyWith(new PedalDraft("b")));
    }

    [Fact]
    public void An_unusable_time_keeps_the_last_one_finished_not_a_part_typed_one()
    {
        var time = new PressTime(500);
        time.Text = "600";
        time.Text = "6000";
        Assert.False(time.Usable);
        Assert.Equal(500, time.Value);

        time.Text = "700";
        time.Finish();
        time.Text = "nonsense";
        time.Finish();
        Assert.Equal(700, time.Value);
    }

    [Theory]
    [InlineData("50", true)]
    [InlineData("5000", true)]
    [InlineData("49", false)]
    [InlineData("5001", false)]
    [InlineData("", false)]
    [InlineData("fast", false)]
    public void A_time_must_be_a_number_in_range(string text, bool usable) =>
        Assert.Equal(usable, PedalDraft.TryParseTime(text, out _));
}
