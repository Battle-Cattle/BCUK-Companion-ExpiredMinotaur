using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Serialization;
using BCUKCompanion.ExpiredMinotaur.Wiz.Effects;

namespace BCUKCompanion.ExpiredMinotaur.Wiz.Actions;

/// <summary>What a flash leaves the device showing.</summary>
public enum WizFlashEnd
{
    /// <summary>Turned off.</summary>
    Off,

    /// <summary>Left on, showing the flash colour.</summary>
    FlashColor,

    /// <summary>Put back as it was before the flash, or turned off if that couldn't be read.</summary>
    RestorePrevious,
}

/// <summary>A colour as red, green and blue components.</summary>
/// <param name="R">The red component.</param>
/// <param name="G">The green component.</param>
/// <param name="B">The blue component.</param>
public sealed record WizRgb(byte R, byte G, byte B);

/// <summary>
/// Flashes a light or plug on and off for a while. A light flashes in <see cref="Color"/> or
/// <see cref="Temperature"/>, or as it is when both are null; a plug only switches, ignoring both.
/// </summary>
public sealed class WizFlashAction : WizDeviceActionBase
{
    /// <summary>The <c>kind</c> this action is stored under in actions-config.json.</summary>
    public const string ActionKind = "wiz.flash";

    /// <summary>The colour to flash, or null.</summary>
    public WizRgb? Color { get; set; }

    /// <summary>The white temperature to flash, in kelvin, or null.</summary>
    public int? Temperature { get; set; }

    /// <summary>Flashes per second.</summary>
    public double Rate { get; set; } = 1;

    /// <summary>How long to flash for, in seconds.</summary>
    public double DurationSeconds { get; set; } = 5;

    /// <summary>What the device is left showing.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<WizFlashEnd>))]
    public WizFlashEnd End { get; set; } = WizFlashEnd.RestorePrevious;

    /// <inheritdoc/>
    [JsonIgnore]
    public override string Kind => ActionKind;

    /// <summary>A plug flashes by switching on and off.</summary>
    protected override bool SupportsPlugs => true;

    /// <inheritdoc/>
    protected override string DescribeAction()
    {
        var colour = (Color, Temperature) switch
        {
            ({ } c, _) => $" ({c.R},{c.G},{c.B})",
            (_, { } kelvin) => $" {kelvin}K",
            _ => string.Empty,
        };
        var end = End switch
        {
            WizFlashEnd.Off => "then off",
            WizFlashEnd.FlashColor => "then on",
            _ => "then restore",
        };
        return string.Create(CultureInfo.InvariantCulture, $"Flash{colour} {Rate:0.##}/s for {DurationSeconds:0.##}s, {end}");
    }

    /// <inheritdoc/>
    protected override IReadOnlyList<string> ValidateDeviceSpecific(WizDevice device)
    {
        var errors = new List<string>();
        if (device.DeviceType != WizDeviceType.Plug)
        {
            AddColourErrors(device, errors);
        }

        errors.AddRange(TimingErrors(Rate, DurationSeconds));
        if (!Enum.IsDefined(End))
        {
            errors.Add("Choose what the flash leaves the device showing.");
        }

        return errors;
    }

    /// <summary>
    /// Keeps what the device first answered for the whole run, usable or not, so a retry at a new address doesn't
    /// take the flashing itself for the previous state. A read nothing answered is tried again.
    /// </summary>
    /// <param name="client">The client the action sends with.</param>
    /// <param name="device">The device as listed.</param>
    /// <returns>This run's flash.</returns>
    protected override Func<WizClient, WizDevice, CancellationToken, Task<bool>> Prepare(WizClient client, WizDevice device)
    {
        var answered = false;
        IReadOnlyDictionary<string, object>? previous = null;
        return (sender, target, cancellationToken) => FlashAsync(
            sender,
            target,
            async stop =>
            {
                if (!answered)
                {
                    (answered, previous) = await ReadPreviousAsync(sender, target, stop).ConfigureAwait(false);
                }

                return previous;
            },
            cancellationToken);
    }

    /// <summary>Plays the flash. Being replaced by a newer effect on the device counts as done.</summary>
    /// <param name="client">The client to play it with.</param>
    /// <param name="device">The target device.</param>
    /// <param name="previous">Reads the state to restore, used only when <see cref="End"/> asks for that.</param>
    /// <param name="cancellationToken">Stops the flashing early.</param>
    /// <returns>A task completing with false if the device didn't confirm the state it was left in.</returns>
    private async Task<bool> FlashAsync(
        WizClient client,
        WizDevice device,
        Func<CancellationToken, Task<IReadOnlyDictionary<string, object>?>> previous,
        CancellationToken cancellationToken)
    {
        var lit = device.DeviceType == WizDeviceType.Plug
            ? new WizFrame(true)
            : new WizFrame(true, Color is { } c ? (c.R, c.G, c.B) : null, Temperature);

        // Off is also what a restore falls back to.
        var final = End == WizFlashEnd.FlashColor ? lit : new WizFrame(false);
        var effect = WizFlashEffect.Create(Rate, TimeSpan.FromSeconds(DurationSeconds), lit, final) with
        {
            Capture = End == WizFlashEnd.RestorePrevious ? previous : null,
        };

        var outcome = await client.Effects.RunAsync(device.IpAddress, effect, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return outcome != WizEffectOutcome.FinalStateNotConfirmed;
    }

    /// <summary>Reads the device's state as <c>setPilot</c> params that recreate it.</summary>
    /// <param name="client">The client to read with.</param>
    /// <param name="device">The device to read.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>
    /// A task completing with whether the device answered, and the params, which are null if it didn't or didn't say
    /// whether it's on.
    /// </returns>
    private static async Task<(bool Answered, IReadOnlyDictionary<string, object>? Params)> ReadPreviousAsync(
        WizClient client, WizDevice device, CancellationToken cancellationToken)
    {
        var status = await client.GetPilotAsync(device.IpAddress, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (status?.State is not null)
        {
            return (true, WizRestorePayload.For(status));
        }

        var why = status is null ? "it didn't reply" : "its reply didn't say whether it's on";
        // Trace, so the reason is also logged by Release builds.
        Trace.WriteLine($"Couldn't read Wiz device '{device.Name}' before flashing it, because {why}; turning it off afterwards.");
        return (status is not null, null);
    }

    /// <summary>Checks the light can show the chosen colour or temperature.</summary>
    /// <param name="device">The target light.</param>
    /// <param name="errors">Where to add what's wrong.</param>
    private void AddColourErrors(WizDevice device, List<string> errors)
    {
        if (Color is not null && Temperature is not null)
        {
            errors.Add("Choose a color or a color temperature, not both.");
        }

        if (Color is not null && !device.SupportsColor)
        {
            errors.Add($"{device.Name} does not support color.");
        }

        if (Temperature is not { } kelvin)
        {
            return;
        }

        var setting = WizLightSettingAction.ColorTemperatureSetting;
        if (!setting.IsSupportedBy(device))
        {
            errors.Add($"{device.Name} does not support {setting.Capability}.");
        }

        if (!setting.Accepts([kelvin]))
        {
            errors.Add(setting.OutOfRangeMessage);
        }
    }

    /// <summary>Checks a rate and duration, alone and together, against the effect engine's limits.</summary>
    /// <param name="rate">Flashes per second.</param>
    /// <param name="seconds">How long to flash for, in seconds.</param>
    /// <returns>Every problem found; empty when there are none.</returns>
    internal static IReadOnlyList<string> TimingErrors(double rate, double seconds)
    {
        var errors = new List<string>();
        // Written so that NaN fails too.
        var rateOk = rate >= WizFlashEffect.MinRate && rate <= WizFlashEffect.MaxRate;
        var durationOk = seconds >= WizEffect.MinFrameTime.TotalSeconds && seconds <= WizEffect.MaxDuration.TotalSeconds;
        if (!rateOk)
        {
            errors.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"Flash rate must be between {WizFlashEffect.MinRate} and {WizFlashEffect.MaxRate:0.#} per second."));
        }

        if (!durationOk)
        {
            errors.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"Flash duration must be between {WizEffect.MinFrameTime.TotalSeconds} and {WizEffect.MaxDuration.TotalSeconds} seconds."));
        }

        // Two frames per flash.
        if (rateOk && durationOk && rate * seconds * 2 > WizEffect.MaxFrames)
        {
            errors.Add($"Too many flashes: lower the rate or the duration to at most {WizEffect.MaxFrames / 2} flashes.");
        }

        return errors;
    }
}
