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

    /// <summary>Sends the saved state.</summary>
    /// <param name="client">The client that kept the state and sends it.</param>
    /// <param name="device">The device to restore.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>Whether the device accepted it.</returns>
    /// <exception cref="InvalidOperationException">Nothing has been saved in the slot.</exception>
    protected override async Task<bool> SendAsync(WizClient client, WizDevice device, CancellationToken cancellationToken)
    {
        // Thrown, not returned: false would search the network for a device that isn't the problem.
        var status = client.SavedStates.Find(device.Id, Slot)
            ?? throw new InvalidOperationException($"No saved state for {device.Name}. Run Save state first.");

        return await client.SetPilotAsync(device.IpAddress, WizRestorePayload.For(status), cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }
}
