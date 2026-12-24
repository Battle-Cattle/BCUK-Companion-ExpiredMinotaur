using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using BCUKCompanion.ExpiredMinotaur.Wiz.Actions;
using BCUKCompanion.ExpiredMinotaur.Wiz.Effects;
using Brushes = System.Windows.Media.Brushes;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace BCUKCompanion.ExpiredMinotaur.Wiz.UI;

/// <summary>What a flash lights the device with.</summary>
internal enum WizFlashLight
{
    /// <summary>Whatever the device already shows; all a plug can do.</summary>
    Current,

    /// <summary>A chosen colour.</summary>
    Color,

    /// <summary>A chosen white temperature.</summary>
    White,
}

/// <summary>
/// The flash action's fields in <see cref="WizActionEditor"/>. The colour and temperature sliders are the editor's;
/// this only says which of them to show.
/// </summary>
internal sealed class WizFlashPanel
{
    /// <summary>One entry in a picker.</summary>
    /// <typeparam name="T">What the entry stands for.</typeparam>
    /// <param name="Value">What picking it chooses.</param>
    /// <param name="Name">The name shown.</param>
    private sealed record Choice<T>(T Value, string Name)
    {
        /// <summary>The name shown in the picker.</summary>
        /// <returns><see cref="Name"/>.</returns>
        public override string ToString() => Name;
    }

    private static readonly Choice<WizFlashLight> CurrentChoice = new(WizFlashLight.Current, "Current color");
    private static readonly Choice<WizFlashLight> ColorChoice = new(WizFlashLight.Color, "Color");
    private static readonly Choice<WizFlashLight> WhiteChoice = new(WizFlashLight.White, "White");

    private static readonly Choice<WizFlashEnd>[] Ends =
    [
        new(WizFlashEnd.RestorePrevious, "Restore previous state"), new(WizFlashEnd.Off, "Turn off"), new(WizFlashEnd.FlashColor, "Stay lit"),
    ];

    private readonly ComboBox lightCombo = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly ComboBox endCombo = new() { ItemsSource = Ends, SelectedIndex = 0 };
    private readonly TextBox rateBox = new() { Text = "1", Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBox durationBox = new() { Text = "5", Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock errorText = new() { Foreground = Brushes.Red, TextWrapping = TextWrapping.Wrap };

    /// <summary>Whether the selected device is a plug, which ignores any colour or temperature.</summary>
    private bool colourIgnored;

    /// <summary>Creates the fields with a new flash's defaults.</summary>
    public WizFlashPanel()
    {
        lightCombo.SelectionChanged += (_, _) => LightChanged?.Invoke();
        rateBox.TextChanged += (_, _) => ShowErrors();
        durationBox.TextChanged += (_, _) => ShowErrors();

        LightView = new StackPanel { Children = { new TextBlock { Text = "Flash with" }, lightCombo } };
        TimingView = new StackPanel
        {
            Margin = new Thickness(0, 0, 0, 8),
            Children =
            {
                new TextBlock { Text = string.Create(CultureInfo.InvariantCulture, $"Flashes per second ({WizFlashEffect.MinRate}-{WizFlashEffect.MaxRate})") },
                rateBox,
                new TextBlock { Text = "Duration (seconds)" },
                durationBox,
                new TextBlock { Text = "Afterwards" },
                endCombo,
                errorText,
            },
        };
        ShowErrors();
    }

    /// <summary>Raised when <see cref="Light"/> may have changed.</summary>
    public event Action? LightChanged;

    /// <summary>The "Flash with" picker, shown above the sliders.</summary>
    public StackPanel LightView { get; }

    /// <summary>The rate, duration and end fields, with what's wrong with them.</summary>
    public StackPanel TimingView { get; }

    /// <summary>What the flash lights the device with.</summary>
    public WizFlashLight Light => (lightCombo.SelectedItem as Choice<WizFlashLight>)?.Value ?? WizFlashLight.Current;

    /// <summary>Offers only what the device can show, keeping the current choice when it's still offered.</summary>
    /// <param name="device">The selected device, or null when none is selected.</param>
    public void SetDevice(WizDevice? device)
    {
        colourIgnored = device is { DeviceType: WizDeviceType.Plug };
        var choices = new List<Choice<WizFlashLight>> { CurrentChoice };
        if (device is { DeviceType: WizDeviceType.Light } light)
        {
            if (WizLightSettingAction.ColorSetting.IsSupportedBy(light))
            {
                choices.Add(ColorChoice);
            }

            if (WizLightSettingAction.ColorTemperatureSetting.IsSupportedBy(light))
            {
                choices.Add(WhiteChoice);
            }
        }

        var previous = lightCombo.SelectedItem as Choice<WizFlashLight>;
        lightCombo.ItemsSource = choices;
        lightCombo.SelectedItem = previous is not null && choices.Contains(previous) ? previous : CurrentChoice;
    }

    /// <summary>
    /// Shows an existing action's light choice, rate, duration and end. A choice the light or the action can't
    /// keep is left blank, so saving doesn't change it unasked.
    /// </summary>
    /// <param name="action">The action being edited.</param>
    public void Load(WizFlashAction action)
    {
        var light = (action.Color, action.Temperature) switch
        {
            ({ }, _) => WizFlashLight.Color,
            (_, { }) => WizFlashLight.White,
            _ => WizFlashLight.Current,
        };
        var offered = lightCombo.Items.OfType<Choice<WizFlashLight>>().FirstOrDefault(c => c.Value == light);
        lightCombo.SelectedItem = offered ?? (colourIgnored ? CurrentChoice : null);
        rateBox.Text = action.Rate.ToString(CultureInfo.InvariantCulture);
        durationBox.Text = action.DurationSeconds.ToString(CultureInfo.InvariantCulture);
        endCombo.SelectedItem = Ends.FirstOrDefault(c => c.Value == action.End);
    }

    /// <summary>Builds the action from the fields; their ranges are checked by the action's own validation.</summary>
    /// <param name="deviceId">The target device.</param>
    /// <param name="color">The colour sliders' value, used when <see cref="Light"/> is colour.</param>
    /// <param name="kelvin">The temperature slider's value, used when <see cref="Light"/> is white.</param>
    /// <param name="error">Why no action could be built, when null is returned.</param>
    /// <returns>The new action, or null when a picker is blank or the rate or duration isn't a number.</returns>
    public WizFlashAction? TryBuild(Guid deviceId, WizRgb color, int kelvin, out string? error)
    {
        if (!TryParse(rateBox.Text, out var rate) || !TryParse(durationBox.Text, out var seconds))
        {
            error = "Enter the flash rate and duration as numbers.";
            return null;
        }

        if (lightCombo.SelectedItem is null)
        {
            error = "Choose what to flash with.";
            return null;
        }

        if (endCombo.SelectedItem is not Choice<WizFlashEnd> end)
        {
            error = "Choose what the flash leaves the device showing.";
            return null;
        }

        error = null;
        return new WizFlashAction
        {
            DeviceId = deviceId,
            Color = Light == WizFlashLight.Color ? color : null,
            Temperature = Light == WizFlashLight.White ? kelvin : null,
            Rate = rate,
            DurationSeconds = seconds,
            End = end.Value,
        };
    }

    /// <summary>Reads a number written with "." or the current culture's separator.</summary>
    /// <param name="text">The text to read.</param>
    /// <param name="value">The number, when true is returned.</param>
    /// <returns>Whether the text is a number.</returns>
    private static bool TryParse(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        || double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);

    /// <summary>Says under the fields what's wrong with the rate and duration, as they're typed.</summary>
    private void ShowErrors() =>
        errorText.Text = TryParse(rateBox.Text, out var rate) && TryParse(durationBox.Text, out var seconds)
            ? string.Join(Environment.NewLine, WizFlashAction.TimingErrors(rate, seconds))
            : "Enter the flash rate and duration as numbers.";
}
