using System.ComponentModel;
using System.Windows.Controls;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.ExpiredMinotaur.FootPedal;
using BCUKCompanion.ExpiredMinotaur.FootPedal.UI;
using BCUKCompanion.ExpiredMinotaur.Tests.Treadmill;
using BCUKCompanion.ExpiredMinotaur.Wiz;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.FootPedal.UI;

public sealed class PedalsTabTests : IDisposable
{
    private const string Device = "VID_3553&PID_B001&MI_00";
    private readonly TempActionsStore temp = new();
    private readonly FakeTreadmill treadmill = new();
    private readonly List<FakeInput> inputs = [];

    public void Dispose()
    {
        treadmill.Client.Dispose();
        temp.Dispose();
    }

    private PedalService Service(Func<bool>? refuse = null) => new(
        () =>
        {
            if (refuse?.Invoke() == true)
            {
                throw new Win32Exception("refused");
            }

            inputs.Add(new FakeInput());
            return inputs[^1];
        },
        new FakeTimeProvider());

    // The window comes back as an object, so this class's own signatures name no WPF type (see WindowsOnly).
    private object Open(PedalService? service) =>
        new ActionsSettingsWindow(
            temp.Store, new WizClient(), treadmill.Client, new ActionsWindowOptions(Pedals: service));

    private void PressAndRelease(int key)
    {
        inputs[^1].Press(new KeyChange(Device, key, true));
        inputs[^1].Press(new KeyChange(Device, key, false));
    }

    [SkippableFact]
    public void A_pedal_is_added_detected_named_timed_and_saved()
    {
        WindowsOnly.Skip();
        using var service = Service();
        WpfTest.Run(async () =>
        {
            var window = (ActionsSettingsWindow)Open(service);
            var tab = WpfTest.All<PedalsTab>(window).Single();

            WpfTest.Click(tab, "Add Pedal");
            var boxes = WpfTest.All<TextBox>(tab).ToList();
            var name = boxes.Single(b => b.Text == "Pedal 1");
            name.Text = "Left";
            boxes.Single(b => b.Text == "300").Text = "250";
            boxes.Single(b => b.Text == "500").Text = "nonsense";
            var warning = WpfTest.All<TextBlock>(tab).Single(t => t.Text.StartsWith("Enter a time from"));
            boxes.Single(b => b.Text == "250").Text = "260";
            // Still wrong in the other box.
            Assert.Equal(System.Windows.Visibility.Visible, warning.Visibility);
            boxes.Single(b => b.Text == "260").Text = "250";

            WpfTest.Click(tab, "Detect pedal");
            PressAndRelease(66);
            await WpfTest.WaitUntil(() => WpfTest.Texts(window).Contains("Pedal detected. Save to use it."));
            Assert.Contains($"Key B on {Device}", WpfTest.Texts(tab));
            Assert.True(inputs[^1].Disposed);

            WpfTest.Click(window, "Save");
            await WpfTest.WaitUntil(() => WpfTest.Texts(window).Any(t => t.StartsWith("Saved to")));
        });

        var saved = temp.Store.Load();
        var pedal = Assert.Single(saved.Pedals);
        Assert.Equal(("Left", Device, 66), (pedal.Name, pedal.DeviceId, pedal.Key));
        Assert.Equal((250, 500), (saved.PedalDoubleTapMs, saved.PedalHoldMs));
    }

    [SkippableFact]
    public void Detecting_can_be_cancelled_and_warns_about_a_shared_key()
    {
        WindowsOnly.Skip();
        temp.Store.Save(new ActionsConfig
        {
            Pedals = [new Pedal { Name = "Left", DeviceId = Device, Key = 66 }, new Pedal { Name = "Right" }],
        });
        using var service = Service();
        WpfTest.Run(async () =>
        {
            var window = (ActionsSettingsWindow)Open(service);
            var tab = WpfTest.All<PedalsTab>(window).Single();
            var list = WpfTest.All<ListBox>(tab).First();
            list.SelectedIndex = 1;

            WpfTest.Click(tab, "Detect pedal");
            WpfTest.Click(tab, "Cancel");
            Assert.True(inputs[^1].Disposed);
            Assert.Contains("No pedal detected yet", WpfTest.Texts(tab));

            WpfTest.Click(tab, "Detect pedal");
            PressAndRelease(66);
            await WpfTest.WaitUntil(() => WpfTest.Texts(window).Any(t => t.Contains("Left has the same key")));

            WpfTest.Click(tab, "Detect pedal");
            window.Close();
        });

        Assert.All(inputs, i => Assert.True(i.Disposed));
    }

    [SkippableFact]
    public void While_detecting_keys_do_nothing_and_a_press_cancelled_in_time_is_ignored()
    {
        WindowsOnly.Skip();
        temp.Store.Save(new ActionsConfig { Pedals = [new Pedal { Name = "Left" }] });
        using var service = Service();
        WpfTest.Run(async () =>
        {
            var window = (ActionsSettingsWindow)Open(service);
            window.ShowActivated = false;
            window.Show();
            var tab = WpfTest.All<PedalsTab>(window).Single();
            // Selects the Pedals tab, so the pedal's column has a presentation source for key events.
            WpfTest.All<TabControl>(window).First().SelectedIndex = 3;
            tab.UpdateLayout();
            bool Swallowed()
            {
                var source = System.Windows.PresentationSource.FromVisual(window)!;
                var press = new System.Windows.Input.KeyEventArgs(
                    System.Windows.Input.Keyboard.PrimaryDevice, source, 0, System.Windows.Input.Key.Enter)
                {
                    RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent,
                };
                tab.RaiseEvent(press);
                return press.Handled;
            }

            Assert.False(Swallowed());
            WpfTest.Click(tab, "Detect pedal");
            Assert.True(Swallowed());

            // Reported, but cancelled before the window gets to it.
            PressAndRelease(66);
            WpfTest.Click(tab, "Cancel");
            await Task.Delay(100);

            Assert.Contains("No pedal detected yet", WpfTest.Texts(tab));
            window.Close();
        });
    }

    [SkippableFact]
    public void An_unusable_saved_time_is_warned_about_on_opening()
    {
        WindowsOnly.Skip();
        temp.Store.Save(new ActionsConfig { PedalHoldMs = 10000 });
        using var service = Service();
        WpfTest.Run(() =>
        {
            var tab = WpfTest.All<PedalsTab>((ActionsSettingsWindow)Open(service)).Single();
            var warning = WpfTest.All<TextBlock>(tab).Single(t => t.Text.StartsWith("Enter a time from"));

            Assert.Equal(System.Windows.Visibility.Visible, warning.Visibility);
            Assert.Equal(10000, tab.HoldMs);
        });
    }

    [SkippableFact]
    public void Removing_pedals_and_a_refused_detection_are_reported()
    {
        WindowsOnly.Skip();
        temp.Store.Save(new ActionsConfig { Pedals = [new Pedal { Name = "Left", Tap = [new DelayAction()] }] });
        using var service = Service(() => true);
        WpfTest.Run(() =>
        {
            var window = (ActionsSettingsWindow)Open(service);
            var tab = WpfTest.All<PedalsTab>(window).Single();

            WpfTest.Click(tab, "Detect pedal");
            Assert.Contains("Couldn't detect the pedal: refused", WpfTest.Texts(window));

            WpfTest.Click(tab, "Remove Pedal");
            WpfTest.Click(tab, "Remove Pedal");
            Assert.Contains("Select a pedal to remove.", WpfTest.Texts(window));
            Assert.Empty(WpfTest.All<ListBox>(tab).First().Items);
        });
    }

    [SkippableFact]
    public void Without_a_pedal_service_detecting_says_so()
    {
        WindowsOnly.Skip();
        temp.Store.Save(new ActionsConfig { Pedals = [new Pedal()] });
        WpfTest.Run(() =>
        {
            var window = (ActionsSettingsWindow)Open(null);

            WpfTest.Click(WpfTest.All<PedalsTab>(window).Single(), "Detect pedal");

            Assert.Contains("Pedals can't be detected here.", WpfTest.Texts(window));
        });
    }
}
