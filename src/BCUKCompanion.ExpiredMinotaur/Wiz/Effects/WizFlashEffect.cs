namespace BCUKCompanion.ExpiredMinotaur.Wiz.Effects;

/// <summary>Builds the frames of a flash: on and off in equal halves, as many times a second as asked.</summary>
internal static class WizFlashEffect
{
    /// <summary>The slowest rate, in flashes per second.</summary>
    public const double MinRate = 0.1;

    /// <summary>
    /// The fastest rate, in flashes per second. Each half must last <see cref="WizEffect.MinFrameTime"/>, which
    /// allows a third of a flash per second more; this is the round figure shown to the user.
    /// </summary>
    public const double MaxRate = 3.3;

    /// <summary>
    /// Builds the effect. It starts on, and a half that would be shorter than <see cref="WizEffect.MinFrameTime"/>
    /// at the end is left out, so the one before it lasts a little longer.
    /// </summary>
    /// <param name="rate">Flashes per second, from <see cref="MinRate"/> to <see cref="MaxRate"/>.</param>
    /// <param name="duration">How long to flash for, at least <see cref="WizEffect.MinFrameTime"/>.</param>
    /// <param name="on">What the device shows while lit.</param>
    /// <param name="final">What it's left showing.</param>
    /// <returns>The effect; check it with <see cref="WizEffect.Validate"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The rate is outside the range.</exception>
    public static WizEffect Create(double rate, TimeSpan duration, WizFrame on, WizFrame final)
    {
        // Checked here too: a rate of zero or less would add frames until memory ran out.
        if (rate is not (>= MinRate and <= MaxRate))
        {
            throw new ArgumentOutOfRangeException(nameof(rate), rate, $"The rate must be {MinRate} to {MaxRate}.");
        }

        var half = TimeSpan.FromTicks((long)Math.Round(TimeSpan.TicksPerSecond / (2 * rate)));
        var off = new WizFrame(false);
        var frames = new List<WizTimedFrame>();
        for (var at = TimeSpan.Zero; at <= duration - WizEffect.MinFrameTime; at += half)
        {
            frames.Add(new WizTimedFrame(at, frames.Count % 2 == 0 ? on : off));
        }

        return new WizEffect(frames, duration, final);
    }
}
