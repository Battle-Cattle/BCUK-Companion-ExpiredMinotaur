using System.Text.Json.Serialization;
using BCUKCompanion.Core.Actions;

namespace BCUKCompanion.ExpiredMinotaur.Treadmill.Actions;

/// <summary>
/// Nudges the treadmill's target speed by a delta (e.g. "+1 km/h" on a channel-point
/// redemption). There's no Start/Stop kind — the treadmill is expected to already be
/// running before any bot event fires.
/// </summary>
public sealed class TreadmillNudgeSpeedAction : IDeviceEventAction
{
    /// <summary>The <c>kind</c> this action is stored under in actions-config.json.</summary>
    public const string ActionKind = "treadmill.nudgeSpeed";

    /// <summary>Why a nudge fails while the treadmill isn't connected.</summary>
    public const string NotConnectedMessage = "The treadmill isn't connected. Open Actions... and click Connect Treadmill.";

    /// <summary>How much to change the target speed by, in km/h; negative slows down.</summary>
    public double DeltaKmh { get; set; }

    /// <inheritdoc/>
    [JsonIgnore]
    public string Kind => ActionKind;

    /// <summary>Names the treadmill, so other runs using it wait their turn.</summary>
    /// <param name="context">Unused: there is only one treadmill.</param>
    /// <returns>The treadmill's single key.</returns>
    public IReadOnlyCollection<string> GetDeviceKeys(IEventActionContext context) => ["treadmill"];

    /// <summary>Describes the action for the mappings list, e.g. "Speed up by 1.0 km/h".</summary>
    /// <param name="context">Unused: the description needs no live state.</param>
    /// <returns>"Speed up by N km/h" for a zero or positive delta, otherwise "Slow down by N km/h".</returns>
    public string Describe(IEventActionContext context) => DeltaKmh >= 0
        ? $"Speed up by {DeltaKmh:0.0} km/h"
        : $"Slow down by {Math.Abs(DeltaKmh):0.0} km/h";

    // Connection state is deliberately not checked here — the treadmill is connected
    // separately (see TreadmillClient), so mappings must be configurable while it's off or
    // unpaired. ExecuteAsync reports a disconnected treadmill instead, when the action runs.
    /// <summary>Rejects a zero delta, which would do nothing.</summary>
    /// <param name="context">Unused: see the comment above.</param>
    /// <returns>One error for a zero delta; otherwise empty.</returns>
    public IReadOnlyList<string> Validate(IEventActionContext context)
        => DeltaKmh == 0 ? ["Delta must be non-zero."] : [];

    /// <summary>Nudges the connected treadmill's target speed by <see cref="DeltaKmh"/>.</summary>
    /// <param name="context">Must provide a <see cref="TreadmillActionContext"/>.</param>
    /// <param name="cancellationToken">Cancels the nudge.</param>
    /// <returns>Whether the treadmill accepted the new target.</returns>
    /// <exception cref="InvalidOperationException">The context has no <see cref="TreadmillActionContext"/>, or the treadmill isn't connected (<see cref="NotConnectedMessage"/>).</exception>
    public async Task<bool> ExecuteAsync(IEventActionContext context, CancellationToken cancellationToken)
    {
        var client = context.GetService<TreadmillActionContext>()?.Client
            ?? throw new InvalidOperationException("Treadmill action context not available.");

        if (!client.IsConnected)
        {
            // Thrown rather than returning false, so the failure balloon and the bot's
            // acknowledgement say why the speed didn't change.
            throw new InvalidOperationException(NotConnectedMessage);
        }

        return await client.NudgeSpeedAsync(DeltaKmh, cancellationToken).ConfigureAwait(false);
    }
}
