namespace BCUKCompanion.ExpiredMinotaur.Wiz.Effects;

/// <summary>A frame and when it's due.</summary>
/// <param name="At">How long after the effect starts the frame is sent.</param>
/// <param name="Frame">What the device should show from then on.</param>
public sealed record WizTimedFrame(TimeSpan At, WizFrame Frame);

/// <summary>A timed sequence of frames, and the state the device is left in afterwards.</summary>
/// <param name="Frames">The frames, in the order they're due.</param>
/// <param name="Duration">How long the effect lasts; the final state is sent when it ends.</param>
/// <param name="Final">The state the device is left in, also when the effect is cancelled, unless <see cref="Capture"/> gives one.</param>
public sealed record WizEffect(IReadOnlyList<WizTimedFrame> Frames, TimeSpan Duration, WizFrame Final)
{
    /// <summary>The shortest time a frame may be shown; provisional until real bulbs are measured (#108).</summary>
    public static readonly TimeSpan MinFrameTime = TimeSpan.FromMilliseconds(150);

    /// <summary>The longest an effect may last.</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromSeconds(60);

    /// <summary>The most frames one effect may send; provisional until real bulbs are measured (#108).</summary>
    public const int MaxFrames = 200;

    /// <summary>
    /// Reads what to leave the device showing, as the effect's turn comes and before anything is sent to it. It
    /// gives the <c>setPilot</c> params to end with, or null to end with <see cref="Final"/>.
    /// </summary>
    public Func<CancellationToken, Task<IReadOnlyDictionary<string, object>?>>? Capture { get; init; }

    /// <summary>Checks the effect against the limits.</summary>
    /// <returns>What's wrong with it, or an empty list if it can run.</returns>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (Duration <= TimeSpan.Zero || Duration > MaxDuration)
        {
            errors.Add($"An effect must last more than 0 and at most {MaxDuration.TotalSeconds} seconds.");
        }

        if (Frames.Count is 0 or > MaxFrames)
        {
            errors.Add($"An effect needs between 1 and {MaxFrames} frames.");
        }
        else if (!FramesAreSpaced())
        {
            errors.Add($"Each frame needs at least {MinFrameTime.TotalMilliseconds} ms before the next one or the end.");
        }

        return errors;
    }

    /// <summary>Whether every frame is due within the effect, and each is shown for at least <see cref="MinFrameTime"/>.</summary>
    /// <returns>True if every frame is spaced widely enough.</returns>
    private bool FramesAreSpaced()
    {
        // Checked first: the subtraction below would overflow on an extreme time.
        if (Frames.Any(f => f.At < TimeSpan.Zero || f.At > Duration))
        {
            return false;
        }

        var ends = Frames.Skip(1).Select(f => f.At).Append(Duration);
        return Frames.Zip(ends).All(pair => pair.Second - pair.First.At >= MinFrameTime);
    }
}
