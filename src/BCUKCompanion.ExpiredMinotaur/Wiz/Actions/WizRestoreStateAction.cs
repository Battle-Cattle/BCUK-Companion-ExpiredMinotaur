using System.Text.Json.Serialization;

namespace BCUKCompanion.ExpiredMinotaur.Wiz.Actions;

/// <summary>Puts a light or plug back as <see cref="WizSaveStateAction"/> found it.</summary>
public sealed class WizRestoreStateAction : WizStateSlotAction
{
    /// <summary>The <c>kind</c> this action is stored under in actions-config.json.</summary>
    public const string ActionKind = "wiz.restoreState";

    /// <inheritdoc/>
    [JsonIgnore]
    public override string Kind => ActionKind;

    /// <inheritdoc/>
    protected override string Verb => "RestoreState";

    /// <summary>
    /// Takes the saved state as the action starts, so a retry at a new address sends the same one, and fails before the
    /// device is looked for when there is nothing to restore, so the message says why.
    /// </summary>
    /// <param name="client">The client that kept the state.</param>
    /// <param name="device">The device to restore.</param>
    /// <returns>This run's send of that state.</returns>
    /// <exception cref="InvalidOperationException">Nothing has been saved in the slot.</exception>
    protected override Func<WizClient, WizDevice, CancellationToken, Task<bool>> Prepare(WizClient client, WizDevice device)
    {
        // Thrown, not returned: false would search the network for a device that isn't the problem.
        var saved = client.SavedStates.Find(device, Slot)
            ?? throw new InvalidOperationException($"No saved state for {device.Name}. Run Save state first.");
        var payload = WizRestorePayload.For(saved);
        return (sender, target, cancellationToken) =>
            sender.SetPilotAsync(target.IpAddress, payload, cancellationToken: cancellationToken);
    }
}
