using BCUKCompanion.ExpiredMinotaur.Wiz.Effects;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.Wiz.Effects;

public sealed class WizFlashEffectTests
{
    private static readonly WizFrame Lit = new(true, (255, 0, 0));
    private static readonly WizFrame Dark = new(false);

    private static double[] Times(WizEffect effect) => [.. effect.Frames.Select(f => f.At.TotalMilliseconds)];

    [Fact]
    public void Create_AlternatesOnAndOffInEqualHalves()
    {
        var effect = WizFlashEffect.Create(1, TimeSpan.FromSeconds(2), Lit, Dark);

        Assert.Equal([0, 500, 1000, 1500], Times(effect));
        Assert.Equal([Lit, Dark, Lit, Dark], effect.Frames.Select(f => f.Frame));
        Assert.Equal(TimeSpan.FromSeconds(2), effect.Duration);
        Assert.Equal(Dark, effect.Final);
    }

    [Fact]
    public void Create_LeavesOutAHalfTooShortToSee()
    {
        var effect = WizFlashEffect.Create(1, TimeSpan.FromSeconds(1.1), Lit, Lit);

        Assert.Equal([0, 500], Times(effect));
        Assert.Empty(effect.Validate());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(3.4)]
    [InlineData(double.NaN)]
    public void Create_AtARateOutOfRange_Throws(double rate) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => WizFlashEffect.Create(rate, TimeSpan.FromSeconds(1), Lit, Dark));

    [Theory]
    [InlineData(0.1, 60)]
    [InlineData(1, 0.15)]
    [InlineData(2.5, 40)]
    public void Create_IsWithinTheEngineLimits(double rate, double seconds) =>
        Assert.Empty(WizFlashEffect.Create(rate, TimeSpan.FromSeconds(seconds), Lit, Dark).Validate());

    [Fact]
    public void Create_AtTheFastestRate_GivesEachHalfAtLeastTheMinimumFrameTime()
    {
        var effect = WizFlashEffect.Create(WizFlashEffect.MaxRate, TimeSpan.FromSeconds(30), Lit, Dark);

        Assert.Equal(198, effect.Frames.Count);
        Assert.All(effect.Frames.Select((frame, i) => (frame.Frame, i)), f => Assert.Equal(f.i % 2 == 0 ? Lit : Dark, f.Frame));
        Assert.All(Times(effect).Zip(Times(effect).Skip(1)), pair => Assert.True(pair.Second - pair.First >= 150));
        Assert.Empty(effect.Validate());
    }
}
