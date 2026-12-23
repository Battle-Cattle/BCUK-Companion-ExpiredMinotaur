using Xunit;
using BCUKCompanion.ExpiredMinotaur.Wiz.Effects;

namespace BCUKCompanion.ExpiredMinotaur.Tests.Wiz.Effects;

public sealed class WizEffectTests
{
    private static WizEffect Effect(int durationMs, params int[] atMs) => new(
        [.. atMs.Select(at => new WizTimedFrame(TimeSpan.FromMilliseconds(at), new WizFrame(true)))],
        TimeSpan.FromMilliseconds(durationMs),
        new WizFrame(false));

    [Fact]
    public void Validate_AcceptsFramesAtTheMinimumSpacing()
    {
        Assert.Empty(Effect(450, 0, 150, 300).Validate());
    }

    [Theory]
    [InlineData(0, new[] { 0 })]
    [InlineData(60001, new[] { 0 })]
    [InlineData(1000, new int[0])]
    [InlineData(1000, new[] { -1 })]
    [InlineData(1000, new[] { 0, 149 })]
    [InlineData(1000, new[] { 300, 100 })]
    [InlineData(1000, new[] { 0, 900 })]
    public void Validate_RejectsAnEffectOutsideTheLimits(int durationMs, int[] atMs)
    {
        Assert.NotEmpty(Effect(durationMs, atMs).Validate());
    }

    [Fact]
    public void Validate_RejectsAnExtremeFrameTimeWithoutOverflowing()
    {
        var effect = Effect(1000, 1) with
        {
            Frames = [new(TimeSpan.FromMilliseconds(1), new WizFrame(true)), new(TimeSpan.MinValue, new WizFrame(true))],
        };

        Assert.NotEmpty(effect.Validate());
    }

    [Fact]
    public void Validate_CapsTheNumberOfFrames()
    {
        var atMs = Enumerable.Range(0, WizEffect.MaxFrames + 1).Select(i => i * 150).ToArray();

        Assert.Single(Effect(31000, atMs).Validate());
        Assert.Empty(Effect(31000, atMs[..WizEffect.MaxFrames]).Validate());
    }

    [Fact]
    public void ToParams_SendsOnlyTheStateForAnOffFrame()
    {
        var parameters = new WizFrame(false, (1, 2, 3), Dimming: 50).ToParams();

        Assert.Equal(["state"], parameters.Keys);
        Assert.Equal(false, parameters["state"]);
    }

    [Fact]
    public void ToParams_SendsAColorInPreferenceToATemperature()
    {
        var parameters = new WizFrame(true, (1, 2, 3), 2700, 50).ToParams();

        Assert.Equal(["state", "r", "g", "b", "dimming"], parameters.Keys);
    }

    [Fact]
    public void ToParams_SendsATemperatureWhenTheresNoColor()
    {
        var parameters = new WizFrame(true, Temperature: 2700).ToParams();

        Assert.Equal(["state", "temp"], parameters.Keys);
        Assert.Equal(2700, parameters["temp"]);
    }
}
