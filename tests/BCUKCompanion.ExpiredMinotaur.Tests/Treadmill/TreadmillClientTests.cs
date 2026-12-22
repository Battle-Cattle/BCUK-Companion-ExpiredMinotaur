using System.Collections.Concurrent;
using BCUKCompanion.ExpiredMinotaur.Treadmill;
using BCUKCompanion.ExpiredMinotaur.Treadmill.Ble;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.Treadmill;

public sealed class TreadmillClientTests : IDisposable
{
    private const ulong Address = 0xA1B2C3D4E5F6;

    private readonly FakeTimeProvider time = new();
    private readonly FakeAdvertisementWatcher watcher = new();
    private readonly List<FakeTreadmillDevice> devices = [];
    private readonly ConcurrentQueue<string> statuses = new();
    private readonly TreadmillClient client;

    public TreadmillClientTests()
    {
        watcher.OnStart.Add(new BleAdvertisement(Address, [FtmsConstants.FitnessMachineService]));
        client = new TreadmillClient(
            new FitnessMachineScanner(() => watcher, time),
            () =>
            {
                var device = new FakeTreadmillDevice { SpeedWhileReadingRange = 3.0 };
                devices.Add(device);
                return device;
            },
            time);
        client.StatusChanged += (_, message) => statuses.Enqueue(message);
    }

    private FakeTreadmillDevice Device => devices[^1];

    public void Dispose() => client.Dispose();

    private async Task ConnectAsync()
    {
        Assert.True(await client.ConnectAsync());
        statuses.Clear();
    }

    [Fact]
    public async Task ConnectAsync_ConnectsAndStartsFromTheBeltsSpeed()
    {
        Assert.True(await client.ConnectAsync());

        Assert.True(client.IsConnected);
        Assert.Equal(3.0, client.TargetSpeedKmh);
        Assert.Equal(3.0, client.CurrentSpeedKmh);
        Assert.Equal((0.5, 10.0, 0.1), (client.MinSpeedKmh, client.MaxSpeedKmh, client.SpeedStepKmh));
        Assert.Equal(["Scanning...", "Connecting...", "Requesting control...", "Connected."], statuses);
        Assert.Equal(new byte[] { FtmsConstants.Opcode.RequestControl }, Assert.Single(Device.Writes));
    }

    [Fact]
    public async Task ForgetTreadmillAsync_DisconnectsAndForgets()
    {
        Assert.True(await client.ConnectAsync(found => Task.FromResult<FitnessMachine?>(found[0])));
        Assert.True(client.HasRememberedTreadmill);
        var changes = new List<TreadmillConnectionChange>();
        client.ConnectionChanged += (_, e) => changes.Add(e.Change);

        await client.ForgetTreadmillAsync();

        Assert.False(client.IsConnected);
        Assert.False(client.HasRememberedTreadmill);
        Assert.Equal([TreadmillConnectionChange.Disconnected], changes);
    }

    [Fact]
    public async Task ConnectAsync_ReportsTheMachinesName()
    {
        watcher.OnStart[0] = watcher.OnStart[0] with { LocalName = "Walker" };

        Assert.True(await client.ConnectAsync(found => Task.FromResult<FitnessMachine?>(found[0])));

        Assert.Equal("Connected to Walker.", statuses.Last());
    }

    [Fact]
    public async Task ConnectAsync_ReportsTheDevicesSetupWarnings()
    {
        Device.Warnings.AddRange(["first", "second"]);

        await client.ConnectAsync();

        Assert.Equal("Connected. WARNING: first | second", statuses.Last());
    }

    [Fact]
    public async Task ConnectAsync_RefusesWhileAlreadyConnected()
    {
        await ConnectAsync();

        Assert.False(await client.ConnectAsync());
        Assert.Equal(["Already connected."], statuses);
    }

    [Fact]
    public async Task ConnectAsync_ReportsNoTreadmillWhenTheScanTimesOut()
    {
        watcher.OnStart.Clear();

        var connect = client.ConnectAsync();
        time.Advance(TimeSpan.FromSeconds(10));

        Assert.False(await connect);
        Assert.Contains("No fitness machine found", statuses.Last());
        Assert.True(watcher.Stopped);
    }

    [Fact]
    public async Task ConnectAsync_ReportsACancelledScan()
    {
        watcher.OnStart.Clear();
        using var cts = new CancellationTokenSource();

        var connect = client.ConnectAsync(cts.Token);
        cts.Cancel();

        Assert.False(await connect);
        Assert.Equal("Connect cancelled.", statuses.Last());
    }

    [Fact]
    public async Task ConnectAsync_ReportsAFailedConnection()
    {
        Device.ConnectSucceeds = false;

        Assert.False(await client.ConnectAsync());
        Assert.Equal("Connection failed.", statuses.Last());
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task ConnectAsync_KeepsTheDefaultRangeWhenTheIncrementIsInvalid()
    {
        Device.SpeedRange = (2.0, 8.0, 0.0);

        await client.ConnectAsync();

        Assert.Equal(
            (FtmsConstants.MinSpeedKmh, FtmsConstants.MaxSpeedKmh, FtmsConstants.SpeedStepKmh),
            (client.MinSpeedKmh, client.MaxSpeedKmh, client.SpeedStepKmh));
        Assert.Contains(statuses, s => s.Contains("invalid increment"));
    }

    [Fact]
    public async Task ConnectAsync_KeepsTheDefaultRangeWhenItCantBeRead()
    {
        Device.SpeedRange = null;

        await client.ConnectAsync();

        Assert.Equal(FtmsConstants.MinSpeedKmh, client.MinSpeedKmh);
        Assert.Contains(statuses, s => s.StartsWith("Could not read Supported Speed Range"));
    }

    [Fact]
    public async Task ConnectAsync_StillConnectsWhenControlIsRefused()
    {
        Device.RequestControlResult = FtmsConstants.ResultControlNotPermitted;

        Assert.True(await client.ConnectAsync());
        Assert.Contains(statuses, s => s.StartsWith("Connected, but control request failed"));
    }

    [Fact]
    public async Task ConnectAsync_StartsFromTheMinimumWhenNoSpeedArrives()
    {
        Device.SpeedWhileReadingRange = null;

        var connect = client.ConnectAsync();
        time.Advance(TimeSpan.FromSeconds(3));

        Assert.True(await connect);
        Assert.Equal(0.5, client.TargetSpeedKmh);
        Assert.Contains(statuses, s => s.StartsWith("No speed reading within 3s"));
    }

    [Fact]
    public async Task ConnectAsync_SeedsTheTargetFromASpeedReportedWhileSubscribing()
    {
        Device.SpeedWhileReadingRange = null;
        Device.SpeedWhileConnecting = 4.2;

        Assert.True(await client.ConnectAsync());

        Assert.Equal(4.2, client.TargetSpeedKmh, 3);
        Assert.DoesNotContain(statuses, s => s.StartsWith("No speed reading"));
    }

    [Fact]
    public async Task ConnectAsync_ClampsAStoppedBeltToTheMinimum()
    {
        Device.SpeedWhileReadingRange = 0;

        await client.ConnectAsync();

        Assert.Equal(0.5, client.TargetSpeedKmh);
        Assert.Contains(statuses, s => s.Contains("(stopped)"));
    }

    [Fact]
    public async Task ConnectAsync_CancelledWhileWaitingForASpeed_DropsTheLiveConnection()
    {
        Device.SpeedWhileReadingRange = null;
        using var cts = new CancellationTokenSource();

        var connect = client.ConnectAsync(cts.Token);
        cts.Cancel();

        Assert.False(await connect);
        Assert.Equal("Connect cancelled.", statuses.Last());
        Assert.True(devices[0].Disposed);
        Assert.Equal(2, devices.Count);
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task Dispose_DuringConnect_FinishesTheCleanupOnceConnectEnds()
    {
        Device.SpeedWhileReadingRange = null;
        var connect = client.ConnectAsync();

        // Connect holds the lock, so Dispose gives up waiting for it after a second and leaves the cleanup to Connect.
        await Task.Run(client.Dispose);
        time.Advance(TimeSpan.FromSeconds(3));

        Assert.False(await connect);
        Assert.True(Device.Disposed);
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task Dispose_ReleasesTheDevice_AndLaterCallsDoNothing()
    {
        await ConnectAsync();

        client.Dispose();

        Assert.True(Device.Disposed);
        Assert.False(client.IsConnected);
        Assert.False(await client.ConnectAsync());
        Assert.False(await client.NudgeSpeedAsync(1));
        await client.DisconnectAsync();
        Assert.Empty(statuses);
    }

    [Fact]
    public async Task NudgeSpeedAsync_DoesNothingWhileDisconnected()
    {
        Assert.False(await client.NudgeSpeedAsync(1));
        Assert.Empty(Device.Writes);
    }

    [Fact]
    public async Task NudgeSpeedAsync_SendsTheNewTargetAndKeepsIt()
    {
        await ConnectAsync();

        Assert.True(await client.NudgeSpeedAsync(1.0));

        Assert.Equal(4.0, client.TargetSpeedKmh, 6);
        Assert.Equal(new byte[] { FtmsConstants.Opcode.SetTargetSpeed, 0x90, 0x01 }, Device.Writes[^1]);
    }

    [Fact]
    public async Task NudgeSpeedAsync_ClampsToTheRange()
    {
        await ConnectAsync();

        Assert.True(await client.NudgeSpeedAsync(-10));

        Assert.Equal(0.5, client.TargetSpeedKmh);
    }

    [Fact]
    public async Task NudgeSpeedAsync_StartsFromASpeedSetOnTheConsole()
    {
        await ConnectAsync();
        Device.ReportSpeed(6.0);

        await client.NudgeSpeedAsync(1.0);

        Assert.Equal(7.0, client.TargetSpeedKmh, 6);
    }

    [Fact]
    public async Task NudgeSpeedAsync_IgnoresAStaleBeltSpeed()
    {
        await ConnectAsync();
        Device.ReportSpeed(6.0);
        time.Advance(TimeSpan.FromSeconds(6));

        await client.NudgeSpeedAsync(1.0);

        Assert.Equal(4.0, client.TargetSpeedKmh, 6);
    }

    [Fact]
    public async Task NudgeSpeedAsync_KeepsTheTargetWhenRejected()
    {
        await ConnectAsync();
        Device.Answer(() => new ControlPointWriteResult(FtmsConstants.Opcode.SetTargetSpeed, true, true, FtmsConstants.ResultInvalidParameter));

        Assert.False(await client.NudgeSpeedAsync(1.0));

        Assert.Equal(3.0, client.TargetSpeedKmh);
        Assert.StartsWith("Nudge failed:", Assert.Single(statuses));
    }

    [Fact]
    public async Task NudgeSpeedAsync_ReportsAFailedWrite()
    {
        await ConnectAsync();
        Device.Answer(() => throw new InvalidOperationException("radio gone"));

        Assert.False(await client.NudgeSpeedAsync(1.0));

        Assert.Equal("Nudge write failed: radio gone", Assert.Single(statuses));
    }

    [Fact]
    public async Task NudgeSpeedAsync_ReturnsFalseWhenCancelled()
    {
        await ConnectAsync();

        Assert.False(await client.NudgeSpeedAsync(1.0, new CancellationToken(canceled: true)));
        Assert.Single(Device.Writes);
    }

    [Fact]
    public async Task FollowTick_AdoptsASpeedSetOnTheConsoleOnceItSettles()
    {
        await ConnectAsync();

        for (var tick = 0; tick < 3; tick++)
        {
            Device.ReportSpeed(6.0);
            time.Advance(TimeSpan.FromSeconds(2));
        }

        Assert.Equal(6.0, client.TargetSpeedKmh, 6);
        Assert.Contains("now following", Assert.Single(statuses));
        Assert.Single(Device.Writes); // following never writes to the treadmill
    }

    [Fact]
    public async Task FollowTick_HoldsTheTargetWithoutReadings()
    {
        await ConnectAsync();

        time.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(3.0, client.TargetSpeedKmh);
        Assert.Empty(statuses);
    }

    [Fact]
    public async Task DisconnectAsync_DropsTheConnectionAndSwapsInAFreshDevice()
    {
        await ConnectAsync();

        await client.DisconnectAsync();

        Assert.False(client.IsConnected);
        Assert.Equal(0, client.CurrentSpeedKmh);
        Assert.True(devices[0].Disposed);
        Assert.Equal(2, devices.Count);
        Assert.Equal(["Disconnected."], statuses);
    }

    [Fact]
    public async Task ConnectionLost_DisconnectsAndSaysWhy()
    {
        await ConnectAsync();

        devices[0].LoseConnection();

        Assert.False(client.IsConnected);
        Assert.StartsWith("Treadmill disconnected", Assert.Single(statuses));
    }

    [Fact]
    public async Task ConnectionLost_FromAReplacedDevice_IsIgnored()
    {
        await ConnectAsync();
        await client.DisconnectAsync();
        await ConnectAsync();

        devices[0].LoseConnection();

        Assert.True(client.IsConnected);
        Assert.Empty(statuses);
    }

    [Fact]
    public async Task ConnectionChanged_SaysWhetherItConnectedWasDisconnectedOrDropped()
    {
        var changes = new ConcurrentQueue<TreadmillConnectionChanged>();
        client.ConnectionChanged += (_, change) => changes.Enqueue(change);

        await ConnectAsync();
        await client.DisconnectAsync();
        await ConnectAsync();
        devices[1].LoseConnection();
        devices[0].LoseConnection(); // Already replaced: no change.

        Assert.Equal(
            [new(TreadmillConnectionChange.Connected, 1), new(TreadmillConnectionChange.Disconnected, 2),
             new(TreadmillConnectionChange.Connected, 3), new TreadmillConnectionChanged(TreadmillConnectionChange.Dropped, 4)],
            changes);
    }

    [Fact]
    public async Task AutoReconnect_ReconnectsAfterADrop_AndCountsAnExistingConnection()
    {
        string memoryFile = Path.Combine(Path.GetTempPath(), $"bcuk-treadmill-{Guid.NewGuid():N}");
        using var auto = BCUKCompanion.ExpiredMinotaur.Treadmill.TreadmillAutoReconnect.Create(client, memoryFile, TimeProvider.System);
        try
        {
            // At launch it was connected last time: one immediate attempt connects it.
            File.WriteAllText(memoryFile, "connected");
            auto.StartAtLaunch();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!client.IsConnected)
            {
                await Task.Delay(10, timeout.Token);
            }

            Assert.True(auto.WasConnected);
        }
        finally
        {
            File.Delete(memoryFile);
        }
    }

    [Fact]
    public async Task ConnectionChanged_IsRaisedAfterTheLock_SoAHandlerCanCallBackIn()
    {
        // A handler that synchronously waits on another lock-taking call would deadlock if
        // Connected were raised while the client still held its lock.
        client.ConnectionChanged += (_, e) =>
        {
            if (e.Change == TreadmillConnectionChange.Connected)
            {
                Assert.True(client.DisconnectAsync().Wait(TimeSpan.FromSeconds(5)));
            }
        };

        Assert.True(await client.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task AutoReconnect_FollowsTheClientsDropsAndDisconnects()
    {
        string memoryFile = Path.Combine(Path.GetTempPath(), $"bcuk-treadmill-{Guid.NewGuid():N}");
        var reconnector = new BCUKCompanion.ExpiredMinotaur.Treadmill.TreadmillReconnector(_ => Task.FromResult(false), new FakeTimeProvider());
        using var auto = new BCUKCompanion.ExpiredMinotaur.Treadmill.TreadmillAutoReconnect(reconnector, memoryFile);
        auto.Attach(client);
        try
        {
            await ConnectAsync();
            Assert.True(auto.WasConnected);

            devices[0].LoseConnection();
            Assert.True(reconnector.IsRunning);

            await client.DisconnectAsync();
            Assert.False(reconnector.IsRunning);
            Assert.False(auto.WasConnected);
        }
        finally
        {
            File.Delete(memoryFile);
        }
    }

    [Fact]
    public async Task AutoReconnect_IgnoresADropDeliveredAfterALaterDisconnect()
    {
        string memoryFile = Path.Combine(Path.GetTempPath(), $"bcuk-treadmill-{Guid.NewGuid():N}");
        var reconnector = new BCUKCompanion.ExpiredMinotaur.Treadmill.TreadmillReconnector(_ => Task.FromResult(false), new FakeTimeProvider());
        using var auto = new BCUKCompanion.ExpiredMinotaur.Treadmill.TreadmillAutoReconnect(reconnector, memoryFile);

        // Subscribed before the auto-reconnect, so it runs first: on the drop it disconnects by hand,
        // which delivers Disconnected to the auto-reconnect before the drop itself reaches it.
        client.ConnectionChanged += (_, e) =>
        {
            if (e.Change == TreadmillConnectionChange.Dropped)
            {
                Assert.True(client.DisconnectAsync().Wait(TimeSpan.FromSeconds(5)));
            }
        };
        auto.Attach(client);
        try
        {
            await ConnectAsync();

            devices[0].LoseConnection();

            Assert.False(reconnector.IsRunning);
            Assert.False(auto.WasConnected);
        }
        finally
        {
            File.Delete(memoryFile);
        }
    }

    [Fact]
    public async Task UnreadableTreadmillData_IsReported()
    {
        await ConnectAsync();

        Device.ReportRaw([0x00]);

        Assert.StartsWith("Treadmill Data parse error:", Assert.Single(statuses));
    }

    [Fact]
    public async Task ForgetTreadmillAsync_StopsAnUnattendedConnectUntilTheUserAsks()
    {
        await ConnectAsync();
        await client.ForgetTreadmillAsync();

        Assert.False(await client.ConnectAsync());
        Assert.False(client.HasRememberedTreadmill);

        Assert.True(await client.ConnectAsync(found => Task.FromResult<FitnessMachine?>(found[0])));
        Assert.True(client.HasRememberedTreadmill);
    }

    [Fact]
    public async Task TheUserIsToldWhenTheTreadmillCantBeSavedOrForgotten()
    {
        // A directory in the file's place can be neither written nor deleted.
        var directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var memory = new TreadmillDeviceMemory(directory);
            using var stuck = new TreadmillClient(
                new FitnessMachineScanner(() => watcher, time),
                () => new FakeTreadmillDevice { SpeedWhileReadingRange = 3.0 },
                time,
                memory);
            stuck.StatusChanged += (_, message) => statuses.Enqueue(message);

            Assert.False(await stuck.ConnectAsync());
            Assert.StartsWith("Couldn't read which treadmill is yours", statuses.Last());

            Assert.True(await stuck.ConnectAsync(found => Task.FromResult<FitnessMachine?>(found[0])));
            Assert.Contains("Couldn't save which treadmill this is", statuses.Last());

            await stuck.ForgetTreadmillAsync();
            Assert.Contains("couldn't be forgotten", statuses.Last());
            Assert.True(stuck.HasRememberedTreadmill);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DisconnectAsync_CancelsAConnectWaitingOnTheTreadmill(bool duringRangeRead)
    {
        var treadmill = new FakeTreadmill(() => new FakeTreadmillDevice { RangeReadHangs = duringRangeRead, WritesHang = !duringRangeRead });
        using var hung = treadmill.Client;
        var connecting = hung.ConnectAsync();

        await hung.DisconnectAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(await connecting);
        Assert.False(hung.IsConnected);
        Assert.True(treadmill.Devices[0].Disposed);
        Assert.Equal(duringRangeRead ? 0 : 1, treadmill.Devices[0].Writes.Count);
    }

    [Fact]
    public async Task DisconnectAsync_CancelsAConnectWaitingOnTheChooser()
    {
        watcher.OnStart.Add(new BleAdvertisement(2, [FtmsConstants.FitnessMachineService]));
        var answer = new TaskCompletionSource<FitnessMachine?>();
        var scanner = new FitnessMachineScanner(() => watcher, time, TimeSpan.FromSeconds(3));
        using var waiting = new TreadmillClient(scanner, () => new FakeTreadmillDevice(), time);
        var asked = new TaskCompletionSource();
        var connecting = waiting.ConnectAsync(_ =>
        {
            asked.SetResult();
            return answer.Task;
        });
        var queued = waiting.ConnectAsync();
        time.Advance(TimeSpan.FromSeconds(3));
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await waiting.DisconnectAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(await connecting);
        Assert.False(await queued);
    }

    [Fact]
    public async Task ForgettingLastsAcrossARestart()
    {
        var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            new TreadmillDeviceMemory(file).Forget();
            var device = new FakeTreadmillDevice { SpeedWhileReadingRange = 3.0 };
            using var restarted = new TreadmillClient(
                new FitnessMachineScanner(() => watcher, time), () => device, time, new TreadmillDeviceMemory(file));

            // As the launch reconnect would, if its own marker couldn't be deleted.
            Assert.False(await restarted.ConnectAsync());
            Assert.Empty(device.ConnectedAddresses);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task DisconnectAsync_CancelsAConnectStillWaitingItsTurn()
    {
        var treadmill = new FakeTreadmill();
        using var busy = treadmill.Client;
        Assert.True(await busy.ConnectAsync());
        var write = new TaskCompletionSource<ControlPointWriteResult>();
        treadmill.Devices[0].HeldWrite = write;
        var nudging = busy.NudgeSpeedAsync(0.5);

        // Queued behind the nudge, which Disconnect doesn't cancel.
        var queued = busy.ConnectAsync();
        var disconnecting = busy.DisconnectAsync();
        Assert.False(await queued.WaitAsync(TimeSpan.FromSeconds(5)));

        write.SetResult(new ControlPointWriteResult(FtmsConstants.Opcode.SetTargetSpeed, true, true, FtmsConstants.ResultSuccess));
        await nudging;
        await disconnecting;
        Assert.False(busy.IsConnected);
    }

    [Fact]
    public async Task ConnectAsync_IsRefusedWhileADisconnectIsUnderWay()
    {
        var treadmill = new FakeTreadmill();
        using var busy = treadmill.Client;
        Task<bool>? raced = null;
        busy.BeforeDisconnectWaits = () => raced = busy.ConnectAsync();

        await busy.DisconnectAsync();

        Assert.False(await raced!);
        Assert.False(busy.IsConnected);

        // Admitted again once the disconnect is done.
        busy.BeforeDisconnectWaits = null;
        Assert.True(await busy.ConnectAsync());
    }

    [Fact]
    public async Task ForgetTreadmillAsync_AdmitsNoConnectUntilItHasForgotten()
    {
        var treadmill = new FakeTreadmill();
        using var forgetting = treadmill.Client;
        Assert.True(await forgetting.ConnectAsync());
        Task<bool>? fromHandler = null;
        forgetting.ConnectionChanged += (_, e) =>
        {
            if (e.Change == TreadmillConnectionChange.Disconnected)
            {
                fromHandler = forgetting.ConnectAsync(found => Task.FromResult<FitnessMachine?>(found[0]));
            }
        };

        await forgetting.ForgetTreadmillAsync();

        Assert.False(await fromHandler!);
        Assert.False(forgetting.IsConnected);
        Assert.False(forgetting.HasRememberedTreadmill);
    }

    [Fact]
    public async Task IsConnecting_CoversTheConnect()
    {
        var treadmill = new FakeTreadmill(() => new FakeTreadmillDevice { RangeReadHangs = true });
        using var slow = treadmill.Client;
        var connecting = slow.ConnectAsync();
        Assert.True(slow.IsConnecting);

        await slow.DisconnectAsync();

        Assert.False(await connecting);
        Assert.False(slow.IsConnecting);
    }

    [Fact]
    public async Task NudgeSpeedAsync_SaysTheOutcomeIsUnknownWhenItTimesOut()
    {
        var treadmill = new FakeTreadmill();
        using var silent = treadmill.Client;
        var statuses = new List<string>();
        silent.StatusChanged += (_, status) => statuses.Add(status);
        Assert.True(await silent.ConnectAsync());
        treadmill.Devices[0].Answer(() => new ControlPointWriteResult(FtmsConstants.Opcode.SetTargetSpeed, false, false, null) { TimedOut = true });

        Assert.False(await silent.NudgeSpeedAsync(0.5));

        Assert.Contains("may or may not have changed", statuses[^1]);
    }

    [Fact]
    public async Task AutoReconnect_IsNotArmedWhenTheTreadmillCouldntBeSaved()
    {
        var directory = Directory.CreateTempSubdirectory().FullName;
        var marker = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            // A directory where the address file should be can't be written.
            using var unsaved = new TreadmillClient(
                new FitnessMachineScanner(() => watcher, time),
                () => new FakeTreadmillDevice { SpeedWhileReadingRange = 3.0 },
                time,
                new TreadmillDeviceMemory(directory));
            using var auto = TreadmillAutoReconnect.Create(unsaved, marker, time);
            File.WriteAllText(marker, "connected");

            Assert.True(await unsaved.ConnectAsync(found => Task.FromResult<FitnessMachine?>(found[0])));

            Assert.False(auto.WasConnected);
        }
        finally
        {
            File.Delete(marker);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ForgetTreadmillAsync_HoldsEvenIfAUsersConnectWasJustAdmitted()
    {
        var treadmill = new FakeTreadmill();
        using var racing = treadmill.Client;
        Task? forgetting = null;
        racing.UserConnectAdmitted = () => forgetting = racing.ForgetTreadmillAsync();

        Assert.False(await racing.ConnectAsync(found => Task.FromResult<FitnessMachine?>(found[0])));
        await forgetting!;

        // An unattended connect stays refused.
        Assert.False(await racing.ConnectAsync());
        Assert.False(racing.IsConnected);
    }

    [Fact]
    public async Task DisconnectAsync_StillDisconnectsWhenStoppingTheScanThrows()
    {
        watcher.OnStart.Clear();
        var connecting = client.ConnectAsync();
        watcher.StopThrows = new InvalidOperationException("radio off");

        await client.DisconnectAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(await connecting);

        // Not left refusing connects.
        watcher.StopThrows = null;
        watcher.OnStart.Add(new BleAdvertisement(Address, [FtmsConstants.FitnessMachineService]));
        Assert.True(await client.ConnectAsync());
    }

    [Fact]
    public async Task ATimedOutNudge_StillWarnsAfterTheLinkIsDropped()
    {
        await ConnectAsync();
        var dropped = new TaskCompletionSource();
        client.ConnectionChanged += (_, _) => dropped.TrySetResult();
        var silent = Device;
        silent.Answer(() =>
        {
            // As FtmsDevice does when a write times out.
            silent.LoseConnection();
            return new ControlPointWriteResult(FtmsConstants.Opcode.SetTargetSpeed, false, false, null) { TimedOut = true };
        });

        Assert.False(await client.NudgeSpeedAsync(0.5));
        await dropped.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains("may or may not have changed", statuses.Last());
    }

    [Fact]
    public async Task AConnectionChange_CarriesItsOwnSaveResult()
    {
        var path = Directory.CreateTempSubdirectory().FullName;
        try
        {
            // A directory where the address file should be can't be written.
            var memory = new TreadmillDeviceMemory(path);
            using var unsaved = new TreadmillClient(
                new FitnessMachineScanner(() => watcher, time),
                () => new FakeTreadmillDevice { SpeedWhileReadingRange = 3.0 },
                time,
                memory);
            var changes = new List<TreadmillConnectionChanged>();
            unsaved.ConnectionChanged += (_, e) => changes.Add(e);

            // A later save succeeds before the first connect is reported.
            unsaved.BeforeConnectionPublished = () =>
            {
                Directory.Delete(path);
                memory.Remember(Address);
            };

            Assert.True(await unsaved.ConnectAsync(found => Task.FromResult<FitnessMachine?>(found[0])));

            Assert.False(memory.SaveFailed);
            Assert.True(Assert.Single(changes).SelectionUnsaved);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ADisconnectLateInAConnect_SavesNoTreadmill()
    {
        var treadmill = new FakeTreadmill(() => new FakeTreadmillDevice(), time);
        using var late = treadmill.Client;
        Task? disconnecting = null;

        // With no speed reading, the last step before saving is a warning about it.
        late.StatusChanged += (_, status) =>
        {
            if (status.Contains("speed", StringComparison.OrdinalIgnoreCase))
            {
                disconnecting ??= late.DisconnectAsync();
            }
        };
        var connecting = late.ConnectAsync();
        time.Advance(TreadmillConnectionSetup.FirstReadingTimeout);

        Assert.False(await connecting.WaitAsync(TimeSpan.FromSeconds(5)));
        await disconnecting!;
        Assert.False(late.HasRememberedTreadmill);
    }

    [Fact]
    public async Task ATimedOutNudge_StillWarnsWhenAUsersDisconnectIsWaiting()
    {
        await ConnectAsync();
        var write = new TaskCompletionSource<ControlPointWriteResult>();
        Device.HeldWrite = write;
        var nudging = client.NudgeSpeedAsync(0.5);
        var disconnecting = client.DisconnectAsync();

        write.SetResult(new ControlPointWriteResult(FtmsConstants.Opcode.SetTargetSpeed, false, false, null) { TimedOut = true });
        await nudging;
        await disconnecting;

        Assert.Contains("may or may not have changed", statuses.Last());
    }

    [Fact]
    public async Task ATimedOutNudge_StillWarnsAfterAQueuedNudgeAlsoFails()
    {
        await ConnectAsync();
        var silent = Device;
        var write = new TaskCompletionSource<ControlPointWriteResult>();
        silent.HeldWrite = write;
        var first = client.NudgeSpeedAsync(0.5);
        var second = client.NudgeSpeedAsync(0.5);
        var disconnecting = client.DisconnectAsync();

        // The second nudge finds the link already dropped, and isn't a timeout.
        silent.HeldWrite = null;
        silent.Answer(() => new ControlPointWriteResult(FtmsConstants.Opcode.SetTargetSpeed, false, false, null));
        write.SetResult(new ControlPointWriteResult(FtmsConstants.Opcode.SetTargetSpeed, false, false, null) { TimedOut = true });
        await first;
        await second;
        await disconnecting;

        Assert.Contains("may or may not have changed", statuses.Last());
    }

    [Fact]
    public async Task AFailedConnect_ReleasesItsDeviceEvenIfTheLinkIsAlreadyGone()
    {
        var failing = Device;
        failing.ConnectSucceeds = false;

        Assert.False(await client.ConnectAsync());

        Assert.True(failing.Disposed);
    }

    [Fact]
    public async Task AnUnattendedConnect_SavesNoNewTreadmill()
    {
        Assert.True(await client.ConnectAsync());

        Assert.False(client.HasRememberedTreadmill);

        // The user's own connect does.
        await client.DisconnectAsync();
        Assert.True(await client.ConnectAsync(found => Task.FromResult<FitnessMachine?>(found[0])));
        Assert.True(client.HasRememberedTreadmill);
    }

    [Fact]
    public async Task AFailedConnect_ForgetsTheBeltSpeedItHeard()
    {
        Device.ReportSpeed(9.0);
        Device.ConnectSucceeds = false;
        Assert.False(await client.ConnectAsync());
        Assert.Equal(0, client.CurrentSpeedKmh);

        // The retry hears no speed of its own.
        Device.SpeedWhileReadingRange = null;
        var connecting = client.ConnectAsync();
        time.Advance(TreadmillConnectionSetup.FirstReadingTimeout);
        Assert.True(await connecting);
        var seeded = client.TargetSpeedKmh;

        Assert.True(await client.NudgeSpeedAsync(1.0));

        Assert.Equal(seeded + 1.0, client.TargetSpeedKmh, 6);
    }

    [Fact]
    public async Task AReportFromAnAbandonedDevice_IsIgnored()
    {
        var abandoned = Device;
        abandoned.ConnectSucceeds = false;
        Assert.False(await client.ConnectAsync());

        abandoned.ReportSpeed(9.0);

        Assert.Equal(0, client.CurrentSpeedKmh);
    }

    [Fact]
    public async Task AnAutomaticReconnect_ReturnsOnlyToTheTreadmillOfThisSession()
    {
        await ConnectAsync();
        await client.DisconnectAsync();
        watcher.OnStart.Clear();
        watcher.OnStart.Add(new BleAdvertisement(Address + 1, [FtmsConstants.FitnessMachineService]));

        var reconnecting = client.ConnectAsync();
        time.Advance(TimeSpan.FromSeconds(30));

        Assert.False(await reconnecting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(Device.ConnectedAddresses);
    }
}
