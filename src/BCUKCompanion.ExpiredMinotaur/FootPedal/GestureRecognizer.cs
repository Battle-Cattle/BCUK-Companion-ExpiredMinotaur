namespace BCUKCompanion.ExpiredMinotaur.FootPedal;

/// <summary>
/// Turns one pedal's down and up events into gestures. It only waits when it has to: with nothing on
/// double tap or hold, a tap fires as the pedal goes down. Extra taps straight after a double tap are
/// ignored, so an accidental triple tap is still one double tap. Times are milliseconds from any steady
/// clock; the owner calls <see cref="Tick"/> once <see cref="Deadline"/> passes.
/// </summary>
/// <param name="useDoubleTap">Whether anything runs on a double tap.</param>
/// <param name="useHold">Whether anything runs on a hold.</param>
/// <param name="doubleTapMs">How long after a release a second press still makes a double tap, in milliseconds.</param>
/// <param name="holdMs">How long a press must last to be a hold, in milliseconds.</param>
internal sealed class GestureRecognizer(bool useDoubleTap, bool useHold, int doubleTapMs, int holdMs)
{
    /// <summary>Where the recognizer is in a press.</summary>
    private enum State
    {
        /// <summary>Nothing pending.</summary>
        Idle,

        /// <summary>Down, and not yet a tap or a hold.</summary>
        Pressed,

        /// <summary>Up after one tap, waiting to see if another follows.</summary>
        AwaitingSecondTap,

        /// <summary>Down, with its gesture already reported.</summary>
        Fired,

        /// <summary>Down after reporting a double tap.</summary>
        DoubleTapped,

        /// <summary>Up after a double tap, swallowing quick extra taps.</summary>
        IgnoringExtraTaps,
    }

    private State state;

    /// <summary>When <see cref="Tick"/> next needs calling, or null when nothing is pending.</summary>
    public long? Deadline { get; private set; }

    /// <summary>The pedal went down. Auto-repeats while it stays down are ignored.</summary>
    /// <param name="now">The current time in milliseconds.</param>
    /// <returns>The gestures this completes, oldest first.</returns>
    public IReadOnlyList<PedalGesture> Down(long now)
    {
        var fired = new List<PedalGesture>();
        if (Tick(now) is { } late)
        {
            fired.Add(late);
        }

        switch (state)
        {
            case State.AwaitingSecondTap:
                Enter(State.DoubleTapped);
                fired.Add(PedalGesture.DoubleTap);
                break;
            case State.IgnoringExtraTaps:
                Enter(State.DoubleTapped);
                break;
            case State.Idle when useDoubleTap || useHold:
                Enter(State.Pressed, useHold ? now + holdMs : null);
                break;
            case State.Idle:
                Enter(State.Fired);
                fired.Add(PedalGesture.Tap);
                break;
        }

        return fired;
    }

    /// <summary>The pedal came up.</summary>
    /// <param name="now">The current time in milliseconds.</param>
    /// <returns>The gesture this completes, or null.</returns>
    public PedalGesture? Up(long now)
    {
        if (Tick(now) is not { } late)
        {
            return Release(now);
        }

        // The hold came due but its timer hadn't run yet; this release ends it.
        if (state == State.Fired)
        {
            Enter(State.Idle);
        }

        return late;
    }

    /// <summary>Handles a release with nothing overdue.</summary>
    /// <param name="now">The current time in milliseconds.</param>
    /// <returns>A tap when the release completes one, otherwise null.</returns>
    private PedalGesture? Release(long now)
    {
        var tapped = state == State.Pressed && !useDoubleTap;
        switch (state)
        {
            case State.Pressed when useDoubleTap:
                Enter(State.AwaitingSecondTap, now + doubleTapMs);
                break;
            case State.DoubleTapped:
                Enter(State.IgnoringExtraTaps, now + doubleTapMs);
                break;
            case State.Pressed:
            case State.Fired:
                Enter(State.Idle);
                break;
        }

        return tapped ? PedalGesture.Tap : null;
    }

    /// <summary>Fires whatever has come due: a hold, or a tap that never got its second tap.</summary>
    /// <param name="now">The current time in milliseconds.</param>
    /// <returns>The gesture that came due, or null.</returns>
    public PedalGesture? Tick(long now)
    {
        if (Deadline is not { } due || now < due)
        {
            return null;
        }

        if (state == State.Pressed)
        {
            Enter(State.Fired);
            return PedalGesture.Hold;
        }

        var wasTap = state == State.AwaitingSecondTap;
        Enter(State.Idle);
        return wasTap ? PedalGesture.Tap : null;
    }

    /// <summary>Forgets any press in progress, e.g. when the pedal is unplugged.</summary>
    public void Reset() => Enter(State.Idle);

    /// <summary>Moves to another state.</summary>
    /// <param name="next">The new state.</param>
    /// <param name="deadline">When the state times out, in milliseconds; null for never.</param>
    private void Enter(State next, long? deadline = null)
    {
        state = next;
        Deadline = deadline;
    }
}
