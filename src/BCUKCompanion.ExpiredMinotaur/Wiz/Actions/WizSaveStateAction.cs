using System.Text.Json.Serialization;

namespace BCUKCompanion.ExpiredMinotaur.Wiz.Actions;

/// <summary>Reads a light's or plug's state and keeps it for <see cref="WizRestoreStateAction"/>.</summary>
public sealed class WizSaveStateAction : WizStateSlotAction
{
    /// <summary>The <c>kind</c> this action is stored under in actions-config.json.</summary>
    public const string ActionKind = "wiz.saveState";

    /// <inheritdoc/>
    [JsonIgnore]
    public override string Kind => ActionKind;

    /// <inheritdoc/>
    protected override string Verb => "SaveState";

    /// <summary>Empties the slot first, so a save that fails can't leave an older state to be restored.</summary>
    /// <param name="client">The client that keeps the state.</param>
    /// <param name="device">The device to save.</param>
    protected override void OnExecuting(WizClient client, WizDevice device) => client.SavedStates.Forget(device.Id, Slot);

    /// <summary>
    /// Reads the state and keeps it. A device that doesn't answer, or doesn't say whether it's on, leaves the slot
    /// empty.
    /// </summary>
    /// <param name="client">The client to read the state with, which also keeps it.</param>
    /// <param name="device">The device to read.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Whether a state was saved.</returns>
    protected override async Task<bool> SendAsync(WizClient client, WizDevice device, CancellationToken cancellationToken)
    {
        var status = await client.GetPilotAsync(device.IpAddress, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (status?.State is null)
        {
            return false;
        }

        client.SavedStates.Save(device.Id, Slot, status);
        return true;
    }
}
