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
    /// <returns>The read for this run, which keeps its result only if no newer save has started since.</returns>
    protected override Func<WizClient, WizDevice, CancellationToken, Task<bool>> Prepare(WizClient client, WizDevice device)
    {
        var ticket = client.SavedStates.Begin(device, Slot);
        return (sender, target, cancellationToken) => ReadAsync(sender, target, ticket, cancellationToken);
    }

    /// <inheritdoc/>
    protected override Task<bool> SendAsync(WizClient client, WizDevice device, CancellationToken cancellationToken) =>
        Prepare(client, device)(client, device, cancellationToken);

    /// <summary>
    /// Reads the state and keeps it. A device that doesn't answer, or doesn't say whether it's on, leaves the slot
    /// empty.
    /// </summary>
    /// <param name="client">The client to read the state with, which also keeps it.</param>
    /// <param name="device">The device to read, at the address to try.</param>
    /// <param name="ticket">This run's ticket for the slot.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Whether the device told its state.</returns>
    private async Task<bool> ReadAsync(WizClient client, WizDevice device, long ticket, CancellationToken cancellationToken)
    {
        var status = await client.GetPilotAsync(device.IpAddress, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (status?.State is null)
        {
            return false;
        }

        client.SavedStates.Save(device, Slot, ticket, status);
        return true;
    }
}
