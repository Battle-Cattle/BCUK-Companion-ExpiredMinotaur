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

    /// <summary>Fails before the device is looked for when there is nothing to restore, so the message says why.</summary>
    /// <param name="client">The client that kept the state.</param>
    /// <param name="device">The device to restore.</param>
    /// <exception cref="InvalidOperationException">Nothing has been saved in the slot.</exception>
    /// <returns>The usual send.</returns>
    protected override Func<WizClient, WizDevice, CancellationToken, Task<bool>> Prepare(WizClient client, WizDevice device)
    {
        SavedState(client, device);
        return base.Prepare(client, device);
    }

    /// <summary>Sends the saved state.</summary>
    /// <param name="client">The client that kept the state and sends it.</param>
    /// <param name="device">The device to restore.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>Whether the device accepted it.</returns>
    /// <exception cref="InvalidOperationException">Nothing has been saved in the slot.</exception>
    protected override async Task<bool> SendAsync(WizClient client, WizDevice device, CancellationToken cancellationToken)
    {
        var payload = WizRestorePayload.For(SavedState(client, device));
        return await client.SetPilotAsync(device.IpAddress, payload, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>The state in the slot.</summary>
    /// <param name="client">The client that kept it.</param>
    /// <param name="device">The device it was read from.</param>
    /// <returns>The saved state.</returns>
    /// <exception cref="InvalidOperationException">Nothing has been saved in the slot.</exception>
    private WizPilotStatus SavedState(WizClient client, WizDevice device) =>
        // Thrown, not returned: false would search the network for a device that isn't the problem.
        client.SavedStates.Find(device, Slot)
            ?? throw new InvalidOperationException($"No saved state for {device.Name}. Run Save state first.");
}
