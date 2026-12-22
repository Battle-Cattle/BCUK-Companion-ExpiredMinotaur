using System.Windows.Controls;
using System.Windows.Threading;
using BCUKCompanion.ExpiredMinotaur.Treadmill;
using BCUKCompanion.ExpiredMinotaur.Treadmill.Ble;
using BCUKCompanion.ExpiredMinotaur.Treadmill.UI;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.Treadmill.UI;

public sealed class TreadmillPanelTests
{
    [SkippableFact]
    public void ConnectAndDisconnect_FollowTheConnection()
    {
        WindowsOnly.Skip();
        var treadmill = new FakeTreadmill();
        WpfTest.Run(async () =>
        {
            var panel = new TreadmillPanel(treadmill.Client);
            var connect = WpfTest.Button(panel, "Connect Treadmill");
            var disconnect = WpfTest.Button(panel, "Disconnect Treadmill");
            Assert.True(connect.IsEnabled);
            Assert.False(disconnect.IsEnabled);

            WpfTest.Click(connect);
            await WpfTest.WaitUntil(() => WpfTest.Texts(panel).Contains("Connected."));
            await WpfTest.WaitUntil(() => WpfTest.Texts(panel).Any(t => t.StartsWith("Current: 3") && t.Contains("Target: 3")));
            Assert.False(connect.IsEnabled);
            Assert.True(disconnect.IsEnabled);

            WpfTest.Click(disconnect);
            await WpfTest.WaitUntil(() => WpfTest.Texts(panel).Contains("Disconnected."));
            Assert.True(connect.IsEnabled);
            Assert.False(disconnect.IsEnabled);

            panel.Detach();
        });
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void AConnectThatThrows_IsReported()
    {
        WindowsOnly.Skip();
        var treadmill = new FakeTreadmill(() => new FakeTreadmillDevice { ConnectThrows = new InvalidOperationException("adapter off") });
        WpfTest.Run(async () =>
        {
            var panel = new TreadmillPanel(treadmill.Client);

            WpfTest.Click(panel, "Connect Treadmill");

            await WpfTest.WaitUntil(() => WpfTest.Texts(panel).Contains("Connect failed: adapter off"));
            Assert.True(WpfTest.Button(panel, "Connect Treadmill").IsEnabled);
        });
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void AfterDetach_StatusMessagesAreIgnored()
    {
        WindowsOnly.Skip();
        var treadmill = new FakeTreadmill();
        WpfTest.Run(async () =>
        {
            var panel = new TreadmillPanel(treadmill.Client);
            panel.Detach();

            await treadmill.Client.DisconnectAsync();
            await Task.Delay(100);

            Assert.DoesNotContain("Disconnected.", WpfTest.Texts(panel));
        });
        treadmill.Client.Dispose();
    }

    [SkippableFact]
    public void ADisconnectBeforeTheChooserOpens_ShowsNoChooser()
    {
        WindowsOnly.Skip();
        var time = new FakeTimeProvider();
        var watcher = new FakeAdvertisementWatcher();
        watcher.OnStart.Add(new BleAdvertisement(1, [FtmsConstants.FitnessMachineService], "Bike"));
        watcher.OnStart.Add(new BleAdvertisement(2, [FtmsConstants.FitnessMachineService], "Walker"));
        using var client = new TreadmillClient(
            new FitnessMachineScanner(() => watcher, time, TimeSpan.FromSeconds(3)), () => new FakeTreadmillDevice(), time);
        WpfTest.Run(async () =>
        {
            var panel = new TreadmillPanel(client);
            var shown = 0;
            panel.ShowDialogWindow = _ =>
            {
                shown++;
                return false;
            };

            WpfTest.Click(panel, "Connect Treadmill");
            // Hold the UI thread until the request to show the chooser is queued behind the Disconnect.
            using var queued = new ManualResetEventSlim();
            panel.Dispatcher.Hooks.OperationPosted += (_, e) =>
            {
                // Status lines are posted from other threads too; only the chooser asks for a machine back.
                if (e.Operation is DispatcherOperation<FitnessMachine?>)
                {
                    queued.Set();
                }
            };
            time.Advance(TimeSpan.FromSeconds(3));
            Assert.True(queued.Wait(TimeSpan.FromSeconds(5)));
            WpfTest.Click(panel, "Disconnect Treadmill");

            await WpfTest.WaitUntil(() => WpfTest.Button(panel, "Connect Treadmill").IsEnabled);
            // Runs only once the queued chooser request has.
            await panel.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            Assert.Equal(0, shown);
            panel.Detach();
        });
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Connect_WithSeveralMachines_AsksWhichOne(bool choose)
    {
        WindowsOnly.Skip();
        var time = new FakeTimeProvider();
        var watcher = new FakeAdvertisementWatcher();
        watcher.OnStart.Add(new BleAdvertisement(1, [FtmsConstants.FitnessMachineService], "Bike"));
        watcher.OnStart.Add(new BleAdvertisement(2, [FtmsConstants.FitnessMachineService], "Walker"));
        var devices = new List<FakeTreadmillDevice>();
        using var client = new TreadmillClient(
            new FitnessMachineScanner(() => watcher, time, TimeSpan.FromSeconds(3)),
            () =>
            {
                var device = new FakeTreadmillDevice { SpeedWhileReadingRange = 3.0 };
                devices.Add(device);
                return device;
            },
            time);
        WpfTest.Run(async () =>
        {
            var panel = new TreadmillPanel(client);
            panel.ShowDialogWindow = window => WpfTest.ShowDialog(window, dialog =>
            {
                if (choose)
                {
                    WpfTest.All<ListBox>(dialog).Single().SelectedIndex = 1;
                    WpfTest.Click(dialog, "Connect");
                }
                else
                {
                    WpfTest.Click(dialog, "Cancel");
                }

                return Task.CompletedTask;
            });

            WpfTest.Click(panel, "Connect Treadmill");
            time.Advance(TimeSpan.FromSeconds(3));

            var expected = choose ? "Connected to Walker." : "Connect cancelled.";
            await WpfTest.WaitUntil(() => WpfTest.Texts(panel).Contains(expected));
            Assert.Equal(choose ? [2UL] : [], devices[0].ConnectedAddresses);
            await WpfTest.WaitUntil(() => WpfTest.Button(panel, "Forget Treadmill").IsEnabled == choose);
            panel.Detach();
        });
    }

    [SkippableFact]
    public void Connect_WhoseWindowClosedDuringTheScan_ShowsNoChooser()
    {
        WindowsOnly.Skip();
        var time = new FakeTimeProvider();
        var watcher = new FakeAdvertisementWatcher();
        watcher.OnStart.Add(new BleAdvertisement(1, [FtmsConstants.FitnessMachineService]));
        watcher.OnStart.Add(new BleAdvertisement(2, [FtmsConstants.FitnessMachineService]));
        var devices = new List<FakeTreadmillDevice>();
        using var client = new TreadmillClient(
            new FitnessMachineScanner(() => watcher, time, TimeSpan.FromSeconds(3)),
            () =>
            {
                var device = new FakeTreadmillDevice();
                devices.Add(device);
                return device;
            },
            time);
        var statuses = new System.Collections.Concurrent.ConcurrentQueue<string>();
        client.StatusChanged += (_, message) => statuses.Enqueue(message);
        WpfTest.Run(async () =>
        {
            var panel = new TreadmillPanel(client);
            var shown = 0;
            panel.ShowDialogWindow = _ =>
            {
                shown++;
                return false;
            };

            WpfTest.Click(panel, "Connect Treadmill");
            panel.Detach();
            time.Advance(TimeSpan.FromSeconds(3));

            await WpfTest.WaitUntil(() => statuses.Contains("Connect cancelled."));
            Assert.Equal(0, shown);
            Assert.Empty(devices[0].ConnectedAddresses);
        });
    }

    [SkippableFact]
    public void Disconnect_CancelsAConnectUnderWay()
    {
        WindowsOnly.Skip();
        var treadmill = new FakeTreadmill(() => new FakeTreadmillDevice { RangeReadHangs = true });
        WpfTest.Run(async () =>
        {
            var panel = new TreadmillPanel(treadmill.Client);
            var disconnect = WpfTest.Button(panel, "Disconnect Treadmill");

            WpfTest.Click(panel, "Connect Treadmill");
            await WpfTest.WaitUntil(() => disconnect.IsEnabled);
            WpfTest.Click(disconnect);

            await WpfTest.WaitUntil(() => WpfTest.Texts(panel).Contains("Disconnected."));
            await WpfTest.WaitUntil(() => WpfTest.Button(panel, "Connect Treadmill").IsEnabled);
            panel.Detach();
        });
        treadmill.Client.Dispose();
    }
}
