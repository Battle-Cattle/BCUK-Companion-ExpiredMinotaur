using BCUKCompanion.Core.Actions;

namespace BCUKCompanion.ExpiredMinotaur.Wiz.Actions;

/// <summary>
/// Shared device-resolution, plug-compatibility, and dispatch boilerplate for the Wiz action
/// kinds that target a specific device (everything except <see cref="DelayAction"/>).
/// </summary>
public abstract class WizDeviceActionBase : IDeviceEventAction
{
    /// <summary>The <see cref="WizDevice.Id"/> of the device the action targets.</summary>
    public Guid DeviceId { get; set; }

    /// <summary>The action's kind, as stored in actions-config.json.</summary>
    public abstract string Kind { get; }

    /// <summary>Whether the action also works on plugs, not just lights.</summary>
    protected abstract bool SupportsPlugs { get; }

    /// <summary>Names the targeted device, so other runs using it wait their turn.</summary>
    /// <param name="context">Unused: the device's id is part of the action.</param>
    /// <returns>A single key made from <see cref="DeviceId"/>.</returns>
    public IReadOnlyCollection<string> GetDeviceKeys(IEventActionContext context) => [$"wiz:{DeviceId}"];

    /// <summary>Describes the action for the mappings list, e.g. "Desk lamp: TurnOn".</summary>
    /// <param name="context">Provides the device list, to show the device's name.</param>
    /// <returns>"Device name: action", with "(unknown device)" if the device is no longer in the list.</returns>
    public string Describe(IEventActionContext context)
    {
        var device = context.GetService<WizActionContext>()?.ResolveDevice(DeviceId);
        return $"{device?.Name ?? "(unknown device)"}: {DescribeAction()}";
    }

    /// <summary>
    /// Checks the device still exists, is a type the action supports, and supports what the action
    /// sets (see <see cref="ValidateDeviceSpecific"/>).
    /// </summary>
    /// <param name="context">Provides the device list.</param>
    /// <returns>Every problem found; empty when the action is valid.</returns>
    public IReadOnlyList<string> Validate(IEventActionContext context)
    {
        var device = context.GetService<WizActionContext>()?.ResolveDevice(DeviceId);
        if (device is null)
        {
            return ["Device not found."];
        }

        var errors = new List<string>();
        if (!WizAddress.IsValid(device.IpAddress))
        {
            errors.Add(InvalidIpMessage(device));
        }

        if (device.DeviceType == WizDeviceType.Plug && !SupportsPlugs)
        {
            errors.Add($"Plugs do not support {Kind}.");
        }

        errors.AddRange(ValidateDeviceSpecific(device));
        return errors;
    }

    /// <summary>
    /// Sends the action to its device. If the device doesn't answer, looks it up by MAC address (it
    /// may have a new IP address) and tries once more there. An address already known to be out of date is
    /// searched for before sending instead, and not searched for again.
    /// </summary>
    /// <param name="context">Must provide a <see cref="WizActionContext"/>.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>Whether the device accepted the command, at its saved address or its new one.</returns>
    /// <exception cref="InvalidOperationException">The context has no Wiz context, or the device no longer exists or has an invalid IP address.</exception>
    public async Task<bool> ExecuteAsync(IEventActionContext context, CancellationToken cancellationToken)
    {
        var wiz = context.GetService<WizActionContext>()
            ?? throw new InvalidOperationException("Wiz action context not available.");
        var device = wiz.ResolveDevice(DeviceId)
            ?? throw new InvalidOperationException("Device not found.");
        var send = Prepare(wiz.Client, device);
        if (!WizAddress.IsValid(device.IpAddress))
        {
            throw new InvalidOperationException(InvalidIpMessage(device));
        }

        var (target, searched) = await TargetAsync(wiz, device, cancellationToken).ConfigureAwait(false);
        if (target is null)
        {
            return false;
        }

        if (await send(wiz.Client, target, cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        // One search per action: a second could toggle back a command that arrived but wasn't acknowledged.
        if (searched)
        {
            return false;
        }

        // No answer: its DHCP lease may have moved it. Look it up by MAC address and try once more there.
        return await wiz.RelocateAsync(target, cancellationToken).ConfigureAwait(false) is { } moved
            && !wiz.IsStale(moved)
            && await send(wiz.Client, moved, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs once as the action starts, before the device is checked, looked for or sent anything, for work that must
    /// happen even when that fails.
    /// </summary>
    /// <param name="client">The client the action sends with.</param>
    /// <param name="device">The device as listed.</param>
    /// <returns>What this run sends with: <see cref="SendAsync"/>, unless the run has state of its own to carry.</returns>
    protected virtual Func<WizClient, WizDevice, CancellationToken, Task<bool>> Prepare(WizClient client, WizDevice device) =>
        SendAsync;

    /// <summary>Where to send first: the listed address, unless it's known to be out of date.</summary>
    /// <param name="wiz">The Wiz context.</param>
    /// <param name="device">The device as listed.</param>
    /// <param name="cancellationToken">Ends any search early.</param>
    /// <returns>
    /// A task whose result is the device to send to (null when its address is out of date and it can't be found),
    /// and whether it was searched for.
    /// </returns>
    private static async Task<(WizDevice? Target, bool Searched)> TargetAsync(WizActionContext wiz, WizDevice device, CancellationToken cancellationToken)
    {
        if (!wiz.IsStale(device))
        {
            return (device, false);
        }

        // Only this action's own search decides: another event clearing the mark confirms nothing here.
        var found = await wiz.LocateAsync(device, cancellationToken).ConfigureAwait(false);

        // Still marked where it was found means a newer search has seen it leave.
        return (found is not null && !wiz.IsStale(found) ? found : null, true);
    }

    /// <summary>The message for a device whose saved IP address can't be used.</summary>
    /// <param name="device">The device with the invalid address.</param>
    /// <returns>A message naming the device and its invalid address.</returns>
    private static string InvalidIpMessage(WizDevice device) =>
        $"Device '{device.Name}' has an invalid IP address '{device.IpAddress}'. Edit the device to fix it.";

    /// <summary>The action-specific part of <see cref="Describe"/>, e.g. "SetBrightness 50%".</summary>
    /// <returns>The text shown after the device name.</returns>
    protected abstract string DescribeAction();

    /// <summary>Checks the device supports what this action sets, and that its values are in range.</summary>
    /// <param name="device">The target device.</param>
    /// <returns>Every problem found; empty when there are none.</returns>
    protected abstract IReadOnlyList<string> ValidateDeviceSpecific(WizDevice device);

    /// <summary>The <c>setPilot</c> params to send. Override this or <see cref="BuildPayloadAsync"/>.</summary>
    /// <returns>An object serialized as the <c>setPilot</c> request's <c>params</c>.</returns>
    protected virtual object BuildPayload()
        => throw new NotSupportedException($"{GetType().Name} must override {nameof(BuildPayload)} or {nameof(BuildPayloadAsync)}.");

    /// <summary>The <c>setPilot</c> params to send, for actions that need to ask the device first; defaults to <see cref="BuildPayload"/>.</summary>
    /// <param name="client">The client to query the device with.</param>
    /// <param name="device">The target device.</param>
    /// <param name="cancellationToken">Cancels any query.</param>
    /// <returns>A task completing with an object serialized as the <c>setPilot</c> request's <c>params</c>.</returns>
    protected virtual Task<object> BuildPayloadAsync(WizClient client, WizDevice device, CancellationToken cancellationToken)
        => Task.FromResult(BuildPayload());

    /// <summary>Builds the payload and sends it with <c>setPilot</c>.</summary>
    /// <param name="client">The client to send with.</param>
    /// <param name="device">The target device.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>Whether the device accepted the command.</returns>
    protected virtual async Task<bool> SendAsync(WizClient client, WizDevice device, CancellationToken cancellationToken)
    {
        var payload = await BuildPayloadAsync(client, device, cancellationToken).ConfigureAwait(false);
        return await client.SetPilotAsync(device.IpAddress, payload, cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
