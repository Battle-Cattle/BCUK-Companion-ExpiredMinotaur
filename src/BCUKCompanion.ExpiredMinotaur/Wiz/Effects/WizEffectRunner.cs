using System.Net;

namespace BCUKCompanion.ExpiredMinotaur.Wiz.Effects;

/// <summary>How an effect ended.</summary>
public enum WizEffectOutcome
{
    /// <summary>It ran to the end and the device confirmed the final state.</summary>
    Completed,

    /// <summary>It was cancelled or replaced by a newer effect; if it had started, the final state was confirmed.</summary>
    Cancelled,

    /// <summary>The device didn't confirm the final state, so it may be left partway through the effect.</summary>
    FinalStateNotConfirmed,
}

/// <summary>
/// Plays effects on WiZ devices, one at a time per address: starting one cancels the one already running
/// there, and waits for its final state to be sent before sending anything.
/// </summary>
/// <remarks>
/// UDP doesn't keep order, so a frame or a resent final state delayed on the network could still arrive after a
/// later confirmed final state, or among the next effect's frames.
/// </remarks>
public sealed class WizEffectRunner
{
    /// <summary>Sends the frames.</summary>
    private readonly WizClient client;

    /// <summary>Times the frames.</summary>
    private readonly TimeProvider timeProvider;

    /// <summary>Set by <see cref="StopAllAsync"/>: the app is exiting, so nothing new may start.</summary>
    private bool stopped;

    /// <summary>Guards <see cref="latest"/>, <see cref="stopped"/> and each run's <see cref="Run.Stopping"/>.</summary>
    private readonly Lock gate = new();

    /// <summary>The newest run for each address that hasn't finished.</summary>
    private readonly Dictionary<string, Run> latest = [];

    /// <summary>Creates a runner.</summary>
    /// <param name="client">Sends the frames.</param>
    /// <param name="timeProvider">Times the frames.</param>
    public WizEffectRunner(WizClient client, TimeProvider timeProvider)
    {
        this.client = client;
        this.timeProvider = timeProvider;
    }

    /// <summary>
    /// How long the final state is resent for, whether or not the effect was cancelled. Tests lengthen it to
    /// hold a run open.
    /// </summary>
    internal TimeSpan FinalStateTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Called as a run's turn comes, before it plays; tests use it to cancel one right there.</summary>
    internal Action? RunStarting { get; init; }

    /// <summary>Called once a run has played, before it's forgotten; tests use it to start a newer one there.</summary>
    internal Action? RunPlayed { get; init; }

    /// <summary>
    /// Plays an effect. Frames are sent without waiting for replies, and one that's overdue by the time the
    /// next is due is dropped. Once anything may have been sent, the final state is always sent too.
    /// </summary>
    /// <param name="ipAddress">The device's IP address.</param>
    /// <param name="effect">What to play.</param>
    /// <param name="cancellationToken">Stops the frames early; the final state is still sent.</param>
    /// <returns>A task completing with how the effect ended.</returns>
    /// <exception cref="ArgumentException">The effect is outside the limits of <see cref="WizEffect.Validate"/>.</exception>
    public async Task<WizEffectOutcome> RunAsync(
        string ipAddress, WizEffect effect, CancellationToken cancellationToken = default)
    {
        // A copy, so a caller that changes its list can't change what was checked.
        effect = effect with { Frames = [.. effect.Frames] };
        var errors = effect.Validate();
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", errors), nameof(effect));
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return WizEffectOutcome.Cancelled;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var run = new Run(stop);
        var address = Normalize(ipAddress);
        var previous = Replace(address, run);
        Run? newer = null;
        WizEffectOutcome outcome;
        try
        {
            if (previous is not null)
            {
                await previous.Finished.Task.ConfigureAwait(false);
            }

            outcome = await PlayInTurnAsync(address, effect, run).ConfigureAwait(false);
            RunPlayed?.Invoke();
        }
        finally
        {
            newer = await FinishAsync(address, run).ConfigureAwait(false);

            // If this one never played, whatever replaced it decides for the run waiting on it.
            run.Plays.TrySetResult(newer is not null && await newer.Plays.Task.ConfigureAwait(false));
        }

        if (outcome != WizEffectOutcome.FinalStateNotConfirmed || newer is null)
        {
            return outcome;
        }

        // Once a newer effect plays, this one's unconfirmed final state no longer matters.
        return await newer.Plays.Task.ConfigureAwait(false) ? WizEffectOutcome.Cancelled : outcome;
    }

    /// <summary>
    /// Cancels every effect, as the app exits, so each device still gets its final state. Effects asked for
    /// afterwards don't start.
    /// </summary>
    /// <returns>A task completing once the running ones have all finished.</returns>
    public Task StopAllAsync()
    {
        lock (gate)
        {
            stopped = true;
            var finished = latest.Values.Select(run => run.Finished.Task).ToArray();
            foreach (var run in latest.Values)
            {
                Cancel(run);
            }

            return Task.WhenAll(finished);
        }
    }

    /// <summary>
    /// One form for an address however it's written, IPv4 written as IPv6 included, so every spelling shares a
    /// device's turn and is sent to the same place.
    /// </summary>
    /// <param name="ipAddress">The device's IP address, as text.</param>
    /// <returns>The address in its usual form, or the text itself if it isn't an address.</returns>
    private static string Normalize(string ipAddress)
    {
        if (!IPAddress.TryParse(ipAddress, out var address))
        {
            return ipAddress;
        }

        return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
    }

    /// <summary>Makes a run the newest for an address and cancels the one it replaces.</summary>
    /// <param name="address">The device's address from <see cref="Normalize"/>.</param>
    /// <param name="run">The new run.</param>
    /// <returns>The run it replaces, or null if the address was idle.</returns>
    private Run? Replace(string address, Run run)
    {
        lock (gate)
        {
            latest.TryGetValue(address, out var previous);
            latest[address] = run;
            if (previous is not null)
            {
                Cancel(previous);
            }

            if (stopped)
            {
                Cancel(run);
            }

            return previous;
        }
    }

    /// <summary>Asks a run to stop. Call with <see cref="gate"/> held, so the run can't be forgotten meanwhile.</summary>
    /// <param name="run">The run to cancel.</param>
    private static void Cancel(Run run)
    {
        // Its callbacks run elsewhere, not under the lock.
        run.Stopping = run.Stop.CancelAsync();
    }

    /// <summary>Plays a run whose turn has come, unless it was cancelled while waiting for it.</summary>
    /// <param name="address">The device's address from <see cref="Normalize"/>.</param>
    /// <param name="effect">What to play.</param>
    /// <param name="run">The run.</param>
    /// <returns>A task completing with how the effect ended.</returns>
    private async Task<WizEffectOutcome> PlayInTurnAsync(string address, WizEffect effect, Run run)
    {
        RunStarting?.Invoke();
        if (run.Stop.IsCancellationRequested)
        {
            return WizEffectOutcome.Cancelled;
        }

        if (await FinalParamsAsync(effect, run.Stop.Token).ConfigureAwait(false) is not { } final)
        {
            return WizEffectOutcome.Cancelled;
        }

        run.Plays.TrySetResult(true);
        return await PlayAsync(address, effect, final, run.Stop.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// What an effect ends with. It's read within the run's turn, so an effect this one replaced has already put the
    /// device back.
    /// </summary>
    /// <param name="effect">The effect about to play.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>
    /// A task completing with the final <c>setPilot</c> params, or null if the run was cancelled while reading them,
    /// before anything was sent that would need undoing.
    /// </returns>
    private static async Task<IReadOnlyDictionary<string, object>?> FinalParamsAsync(
        WizEffect effect, CancellationToken cancellationToken)
    {
        if (effect.Capture is null)
        {
            return effect.Final.ToParams();
        }

        try
        {
            var captured = await effect.Capture(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return captured ?? effect.Final.ToParams();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Forgets a run and lets the one that replaced it start.</summary>
    /// <param name="address">The device's address from <see cref="Normalize"/>.</param>
    /// <param name="run">The run that's over.</param>
    /// <returns>
    /// A task completing, once any cancellation of the run is done with its token source, with the newer run for
    /// the address, or null if there's none.
    /// </returns>
    private async Task<Run?> FinishAsync(string address, Run run)
    {
        Run? newer;
        lock (gate)
        {
            // Read and removed in one step, so a newer run can't slip in between.
            newer = latest.GetValueOrDefault(address);
            if (newer == run)
            {
                latest.Remove(address);
                newer = null;
            }
        }

        await run.Stopping.ConfigureAwait(false);
        run.Finished.SetResult();
        return newer;
    }

    /// <summary>Sends the frames, then the final state however they ended.</summary>
    /// <param name="ipAddress">The device's IP address.</param>
    /// <param name="effect">What to play.</param>
    /// <param name="final">The <c>setPilot</c> params to end with.</param>
    /// <param name="cancellationToken">Stops the frames early.</param>
    /// <returns>A task completing with how the effect ended.</returns>
    private async Task<WizEffectOutcome> PlayAsync(
        string ipAddress, WizEffect effect, IReadOnlyDictionary<string, object> final, CancellationToken cancellationToken)
    {
        var confirmed = false;
        try
        {
            await PlayFramesAsync(ipAddress, effect, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Reported below, once the final state has been sent.
        }
        finally
        {
            confirmed = await client.SetPilotAsync(
                ipAddress, final, FinalStateTimeout, CancellationToken.None).ConfigureAwait(false);
        }

        if (!confirmed)
        {
            return WizEffectOutcome.FinalStateNotConfirmed;
        }

        // Also true when the cancellation arrived while the final state was being sent.
        return cancellationToken.IsCancellationRequested ? WizEffectOutcome.Cancelled : WizEffectOutcome.Completed;
    }

    /// <summary>Sends each frame when it's due, dropping overdue ones, and waits out the effect's duration.</summary>
    /// <param name="ipAddress">The device's IP address.</param>
    /// <param name="effect">What to play.</param>
    /// <param name="cancellationToken">Stops the frames early.</param>
    /// <returns>A task that completes when the effect's duration is up.</returns>
    private async Task PlayFramesAsync(string ipAddress, WizEffect effect, CancellationToken cancellationToken)
    {
        var start = timeProvider.GetTimestamp();
        for (var i = 0; i < effect.Frames.Count; i++)
        {
            var (at, frame) = effect.Frames[i];
            await WaitUntilAsync(start, at, cancellationToken).ConfigureAwait(false);

            var end = i + 1 < effect.Frames.Count ? effect.Frames[i + 1].At : effect.Duration;
            if (timeProvider.GetElapsedTime(start) < end)
            {
                await client.SendPilotAsync(ipAddress, frame.ToParams(), cancellationToken).ConfigureAwait(false);
            }
        }

        await WaitUntilAsync(start, effect.Duration, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Waits until a time measured from the effect's start.</summary>
    /// <param name="start">The timestamp the effect started at.</param>
    /// <param name="at">How long after the start to wait until.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>A task that completes at that time, or at once if it has passed.</returns>
    private async Task WaitUntilAsync(long start, TimeSpan at, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var wait = at - timeProvider.GetElapsedTime(start);
        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, timeProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>One call to <see cref="RunAsync"/>.</summary>
    private sealed class Run
    {
        /// <summary>Creates a run cancelled through <paramref name="stop"/>.</summary>
        /// <param name="stop">Cancels the run's frames.</param>
        public Run(CancellationTokenSource stop)
        {
            Stop = stop;
        }

        /// <summary>Cancels the run's frames.</summary>
        public CancellationTokenSource Stop { get; }

        /// <summary>Completes once the cancellation a newer run asked for has been delivered.</summary>
        public Task Stopping { get; set; } = Task.CompletedTask;

        /// <summary>
        /// Completes with whether this run, or one that replaced it before its turn, went on to play.
        /// </summary>
        public TaskCompletionSource<bool> Plays { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes once the run will send nothing more.</summary>
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
