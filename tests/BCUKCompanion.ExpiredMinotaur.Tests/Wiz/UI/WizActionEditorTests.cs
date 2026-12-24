using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.ExpiredMinotaur.Wiz;
using BCUKCompanion.ExpiredMinotaur.Wiz.Actions;
using BCUKCompanion.ExpiredMinotaur.Wiz.UI;
using Xunit;
using Color = System.Windows.Media.Color;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace BCUKCompanion.ExpiredMinotaur.Tests.Wiz.UI;

public sealed class WizActionEditorTests
{
    private static readonly WizDevice ColorLight = new(Guid.NewGuid(), "Desk", "192.168.1.20", WizDeviceType.Light, true, true, true);
    private static readonly WizDevice Plug = new(Guid.NewGuid(), "Fan", "192.168.1.22", WizDeviceType.Plug, false, false, false);

    public static TheoryData<IEventAction> Actions() =>
    [
        new WizTurnOnAction { DeviceId = ColorLight.Id },
        new WizTurnOffAction { DeviceId = ColorLight.Id },
        new WizToggleAction { DeviceId = Plug.Id },
        new WizSetBrightnessAction { DeviceId = ColorLight.Id, Brightness = 40 },
        new WizSetColorAction { DeviceId = ColorLight.Id, R = 10, G = 20, B = 30 },
        new WizSetColorTemperatureAction { DeviceId = ColorLight.Id, ColorTemperatureKelvin = 3000 },
        new WizFlashAction { DeviceId = ColorLight.Id, Color = new WizRgb(10, 20, 30), Rate = 2.5, DurationSeconds = 0.5 },
        new WizFlashAction { DeviceId = ColorLight.Id, Temperature = 2700, End = WizFlashEnd.FlashColor },
        new WizFlashAction { DeviceId = ColorLight.Id },
        new WizFlashAction { DeviceId = Plug.Id, Rate = 0.5, DurationSeconds = 10 },
    ];

    [SkippableTheory]
    [MemberData(nameof(Actions))]
    public void LoadThenTryBuild_RoundTripsTheAction(IEventAction action)
    {
        WindowsOnly.Skip();
        WpfTest.Run(() => RoundTrip(action));
    }

    private static void RoundTrip(IEventAction action)
    {
        var editor = new WizActionEditor([ColorLight, Plug]);

        Assert.True(editor.CanEdit(action));
        editor.Load(action);
        var built = editor.TryBuild(out var error);

        Assert.Null(error);
        Assert.NotNull(built);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize<object>(action), System.Text.Json.JsonSerializer.Serialize<object>(built));
    }

    [SkippableFact]
    public void WithNoDevices_AsksForOneAndIsntPreferred()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var editor = new WizActionEditor([]);

            Assert.Null(editor.TryBuild(out var error));
            Assert.Equal("Select a device.", error);
            Assert.False(editor.IsPreferredForNewAction);
            Assert.Equal("Wiz Device", editor.DisplayName);
            Assert.Equal("Wiz Device", editor.ToString());
        });
    }

    [SkippableFact]
    public void PreselectsTheFirstDeviceAndTurnOn()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var editor = new WizActionEditor([ColorLight]);

            Assert.True(editor.IsPreferredForNewAction);
            var built = Assert.IsType<WizTurnOnAction>(editor.TryBuild(out _));
            Assert.Equal(ColorLight.Id, built.DeviceId);
            Assert.False(editor.CanEdit(new DelayAction()));
        });
    }

    [SkippableFact]
    public void PickingAPlug_OffersOnlyOnOffKinds_AndKeepsAKindStillOffered()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var editor = new WizActionEditor([ColorLight, Plug]);
            var (deviceCombo, kindCombo) = Combos(editor);

            kindCombo.SelectedIndex = 1; // TurnOff
            deviceCombo.SelectedItem = Plug;

            Assert.Equal(["TurnOn", "TurnOff", "Toggle", "Flash", "SaveState", "RestoreState"], kindCombo.Items.Cast<object>().Select(o => o.ToString()));
            Assert.Equal("TurnOff", kindCombo.SelectedItem?.ToString());
        });
    }

    [SkippableFact]
    public void WithNoKindSelected_AsksForOne()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var editor = new WizActionEditor([ColorLight]);
            Combos(editor).Kind.SelectedItem = null;

            Assert.Null(editor.TryBuild(out var error));
            Assert.Equal("Select an action.", error);
        });
    }

    [SkippableFact]
    public void ShowsOnlyTheSelectedKindsParameters_AndPreviewsThem()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var editor = new WizActionEditor([ColorLight]);
            editor.Load(new WizSetColorAction { DeviceId = ColorLight.Id, R = 1, G = 2, B = 3 });

            var panels = WpfTest.All<StackPanel>(editor.View).Where(p => p.Margin.Bottom == 8 && p.Children.Count > 1 && p.Children[0] is TextBlock).ToList();
            var visible = panels.Where(p => p.Visibility == Visibility.Visible).Select(p => ((TextBlock)p.Children[0]).Text);
            Assert.Contains("Color", visible);
            Assert.DoesNotContain("Brightness", visible);
            var swatch = WpfTest.All<Border>(editor.View).Single(b => b.Width == 32);
            Assert.Equal(Color.FromRgb(1, 2, 3), ((SolidColorBrush)swatch.Background).Color);

            editor.Load(new WizSetBrightnessAction { DeviceId = ColorLight.Id, Brightness = 55 });
            Assert.Contains("55%", WpfTest.Texts(editor.View));

            editor.Load(new WizSetColorTemperatureAction { DeviceId = ColorLight.Id, ColorTemperatureKelvin = 2700 });
            Assert.Contains("2700K", WpfTest.Texts(editor.View));
        });
    }

    [SkippableFact]
    public void Flash_ShowsItsFields_AndTheSlidersForWhatItFlashesWith()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var editor = new WizActionEditor([ColorLight, Plug]);
            editor.Load(new WizFlashAction { DeviceId = ColorLight.Id, Color = new WizRgb(1, 2, 3) });

            var lightCombo = WpfTest.All<ComboBox>(editor.View).ElementAt(2);
            Assert.Equal(["Current color", "Color", "White"], lightCombo.Items.Cast<object>().Select(o => o.ToString()));
            Assert.Equal(3, WpfTest.All<Slider>(editor.View).Count(IsShown));

            lightCombo.SelectedIndex = 2; // White
            Assert.Single(WpfTest.All<Slider>(editor.View), IsShown);

            WpfTest.All<ComboBox>(editor.View).First().SelectedItem = Plug;
            Assert.Equal(["Current color"], lightCombo.Items.Cast<object>().Select(o => o.ToString()));
            Assert.DoesNotContain(WpfTest.All<Slider>(editor.View), IsShown);
        });
    }

    [SkippableTheory]
    [InlineData("fast", "5", "Enter the flash rate and duration as numbers.")]
    [InlineData("9", "5", "Flash rate must be between 0.1 and 3.3 per second.")]
    [InlineData("1", "90", "Flash duration must be between 0.15 and 60 seconds.")]
    public void Flash_SaysWhatIsWrongWithItsNumbers(string rate, string duration, string message)
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var editor = new WizActionEditor([ColorLight]);
            editor.Load(new WizFlashAction { DeviceId = ColorLight.Id });
            var boxes = WpfTest.All<TextBox>(editor.View).ToList();

            boxes[0].Text = rate;
            boxes[1].Text = duration;

            Assert.Contains(message, WpfTest.Texts(editor.View));
        });
    }

    [SkippableFact]
    public void Flash_WithAColorItsLightCannotShow_AsksBeforeChangingIt()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var dimmer = new WizDevice(Guid.NewGuid(), "Hall", "192.168.1.23", WizDeviceType.Light, false, false, true);
            var editor = new WizActionEditor([dimmer]);
            editor.Load(new WizFlashAction { DeviceId = dimmer.Id, Color = new WizRgb(1, 2, 3) });

            Assert.Null(editor.TryBuild(out var error));
            Assert.Equal("Choose what to flash with.", error);

            WpfTest.All<ComboBox>(editor.View).ElementAt(2).SelectedIndex = 0;
            Assert.Null(Assert.IsType<WizFlashAction>(editor.TryBuild(out _)).Color);
        });
    }

    [SkippableFact]
    public void Flash_OnAPlugWithAStoredColor_IsBuiltWithoutIt()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var editor = new WizActionEditor([Plug]);
            editor.Load(new WizFlashAction { DeviceId = Plug.Id, Color = new WizRgb(1, 2, 3) });

            Assert.Null(Assert.IsType<WizFlashAction>(editor.TryBuild(out _)).Color);
        });
    }

    [SkippableFact]
    public void Flash_ForANewAction_RestoresThePreviousState()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var editor = new WizActionEditor([ColorLight]);
            WpfTest.All<ComboBox>(editor.View).First().SelectedItem = ColorLight;
            WpfTest.All<ComboBox>(editor.View).ElementAt(1).SelectedIndex = 6; // Flash

            var built = Assert.IsType<WizFlashAction>(editor.TryBuild(out _));

            Assert.Equal(WizFlashEnd.RestorePrevious, built.End);
            Assert.Contains("Restore previous state", WpfTest.All<ComboBox>(editor.View)
                .SelectMany(combo => combo.Items.Cast<object>()).Select(item => item.ToString()));
        });
    }

    [SkippableFact]
    public void Flash_WithAnUnknownEnd_AsksForOne()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var editor = new WizActionEditor([ColorLight]);
            editor.Load(new WizFlashAction { DeviceId = ColorLight.Id, End = (WizFlashEnd)7 });

            Assert.Null(editor.TryBuild(out var error));
            Assert.Equal("Choose what the flash leaves the device showing.", error);
        });
    }

    [SkippableFact]
    public void SaveAndRestore_KeepTheirSlotName()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            foreach (WizStateSlotAction action in new WizStateSlotAction[]
            {
                new WizSaveStateAction { DeviceId = Plug.Id, Slot = "raid" },
                new WizRestoreStateAction { DeviceId = Plug.Id, Slot = "raid" },
            })
            {
                var editor = new WizActionEditor([Plug]);
                editor.Load(action);

                var built = Assert.IsAssignableFrom<WizStateSlotAction>(editor.TryBuild(out _));

                Assert.Equal(action.Kind, built.Kind);
                Assert.Equal("raid", built.Slot);
            }
        });
    }

    [SkippableFact]
    public void Flash_WithTextForANumber_IsNotBuilt()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var editor = new WizActionEditor([ColorLight]);
            editor.Load(new WizFlashAction { DeviceId = ColorLight.Id });
            WpfTest.All<TextBox>(editor.View).First().Text = string.Empty;

            Assert.Null(editor.TryBuild(out var error));
            Assert.Equal("Enter the flash rate and duration as numbers.", error);
        });
    }

    [SkippableFact]
    public void Sliders_AllGetTheSameWidth_WellAboveTheirValueText()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var editor = new WizActionEditor([ColorLight]);
            var host = new Grid { Width = 400, Height = 300 };
            host.Children.Add(editor.View);
            host.Measure(new Size(400, 300));
            host.Arrange(new Rect(0, 0, 400, 300));

            var widths = new List<double>();
            foreach (var action in new IEventAction[]
            {
                new WizSetBrightnessAction { DeviceId = ColorLight.Id },
                new WizSetColorAction { DeviceId = ColorLight.Id },
                new WizSetColorTemperatureAction { DeviceId = ColorLight.Id },
            })
            {
                editor.Load(action);
                host.UpdateLayout();
                widths.AddRange(WpfTest.All<Slider>(editor.View).Where(IsShown).Select(s => s.ActualWidth));
            }

            Assert.Equal(5, widths.Count);
            Assert.All(widths, w => Assert.Equal(widths[0], w, 0.5));
            Assert.True(widths[0] > 200, $"Sliders were {widths[0]} wide in a 400 wide editor.");
        });
    }

    /// <summary>Whether the element and every ancestor are Visible (IsVisible needs a shown window, which this test avoids).</summary>
    private static bool IsShown(FrameworkElement element)
    {
        for (DependencyObject? node = element; node is not null; node = LogicalTreeHelper.GetParent(node))
        {
            if (node is UIElement { Visibility: not Visibility.Visible })
            {
                return false;
            }
        }

        return true;
    }

    private static (ComboBox Device, ComboBox Kind) Combos(WizActionEditor editor)
    {
        var combos = WpfTest.All<ComboBox>(editor.View).ToList();
        return (combos[0], combos[1]);
    }
}
