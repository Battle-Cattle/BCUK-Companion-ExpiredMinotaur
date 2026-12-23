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
    public WizFlashEnd End { get; set; }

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
        var end = End == WizFlashEnd.Off ? "then off" : "then on";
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

    /// <summary>Plays the flash. Being replaced by a newer effect on the device counts as done.</summary>
    /// <param name="client">The client to play it with.</param>
    /// <param name="device">The target device.</param>
    /// <param name="cancellationToken">Stops the flashing early.</param>
    /// <returns>A task completing with false if the device didn't confirm the state it was left in.</returns>
    protected override async Task<bool> SendAsync(WizClient client, WizDevice device, CancellationToken cancellationToken)
    {
        var lit = device.DeviceType == WizDeviceType.Plug
            ? new WizFrame(true)
            : new WizFrame(true, Color is { } c ? (c.R, c.G, c.B) : null, Temperature);
        var final = End == WizFlashEnd.Off ? new WizFrame(false) : lit;
        var effect = WizFlashEffect.Create(Rate, TimeSpan.FromSeconds(DurationSeconds), lit, final);

        var outcome = await client.Effects.RunAsync(device.IpAddress, effect, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return outcome != WizEffectOutcome.FinalStateNotConfirmed;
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
