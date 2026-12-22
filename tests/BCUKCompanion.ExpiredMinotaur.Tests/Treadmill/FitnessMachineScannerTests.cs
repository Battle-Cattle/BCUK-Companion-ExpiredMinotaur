using BCUKCompanion.ExpiredMinotaur.Treadmill.Ble;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.Treadmill;

public sealed class FitnessMachineScannerTests
{
    private readonly FakeTimeProvider time = new();
    private readonly FakeAdvertisementWatcher watcher = new();
    private readonly FitnessMachineScanner scanner;

    public FitnessMachineScannerTests()
    {
        scanner = new FitnessMachineScanner(() => watcher, time);
    }

    [Fact]
    public async Task WithNoSettleWindow_StopsAtTheFirstFitnessMachine()
    {
        watcher.OnStart.Add(new BleAdvertisement(1, [Guid.NewGuid()]));
        watcher.OnStart.Add(new BleAdvertisement(2, [FtmsConstants.FitnessMachineService]));
        watcher.OnStart.Add(new BleAdvertisement(3, [FtmsConstants.FitnessMachineService]));

        var found = await scanner.ScanAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(2UL, Assert.Single(found).Address);
        Assert.True(watcher.Started);
        Assert.True(watcher.Stopped);
    }

    [Fact]
    public async Task AScanThatFindsTheTreadmill_StopsItsTimeoutTimer()
    {
        var timers = new CountingTimeProvider(time);
        watcher.OnStart.Add(new BleAdvertisement(2, [FtmsConstants.FitnessMachineService]));

        Assert.Single(await new FitnessMachineScanner(() => watcher, timers).ScanAsync(TimeSpan.FromSeconds(10)));

        // The clean-up runs as a continuation, so give it a moment.
        for (var i = 0; i < 100 && timers.Live > 0; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(0, timers.Live);
    }

    /// <summary>Counts the timers created through it that haven't been disposed yet.</summary>
    private sealed class CountingTimeProvider(TimeProvider inner) : TimeProvider
    {
        private int live;

        public int Live => Volatile.Read(ref live);

        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Interlocked.Increment(ref live);
            return new CountedTimer(inner.CreateTimer(callback, state, dueTime, period), () => Interlocked.Decrement(ref live));
        }

        private sealed class CountedTimer(ITimer timer, Action disposed) : ITimer
        {
            private int isDisposed;

            public bool Change(TimeSpan dueTime, TimeSpan period) => timer.Change(dueTime, period);

            public void Dispose()
            {
                if (Interlocked.Exchange(ref isDisposed, 1) == 0)
                {
                    timer.Dispose();
                    disposed();
                }
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    [Fact]
    public async Task ReturnsNullOnceTheTimeoutPasses()
    {
        var scan = scanner.ScanAsync(TimeSpan.FromSeconds(10));
        time.Advance(TimeSpan.FromSeconds(10));

        Assert.Empty(await scan);
        Assert.True(watcher.Stopped);

        // A device found after the scan ended doesn't change the result.
        watcher.Send(new BleAdvertisement(2, [FtmsConstants.FitnessMachineService]));
        Assert.Empty(await scan);
    }

    [Fact]
    public async Task ReturnsNullWhenCancelled()
    {
        using var cts = new CancellationTokenSource();

        var scan = scanner.ScanAsync(TimeSpan.FromSeconds(10), cancellationToken: cts.Token);
        cts.Cancel();

        Assert.Empty(await scan);
        Assert.True(watcher.Stopped);
    }

    [Fact]
    public async Task AnAlreadyCancelledScan_ReturnsNullWithoutStartingTheWatcher()
    {
        watcher.OnStart.Add(new BleAdvertisement(2, [FtmsConstants.FitnessMachineService]));

        Assert.Empty(await scanner.ScanAsync(TimeSpan.FromSeconds(10), cancellationToken: new CancellationToken(true)));
        Assert.False(watcher.Started);
    }

    [Fact]
    public async Task AWatcherThatThrowsWhileStopping_StillCompletesTheScan()
    {
        watcher.StopThrows = new InvalidOperationException("radio off");

        var scan = scanner.ScanAsync(TimeSpan.FromSeconds(10));
        time.Advance(TimeSpan.FromSeconds(10));

        Assert.Empty(await scan.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(watcher.Stopped);
        Assert.False(watcher.HasListeners);
    }

    [Fact]
    public async Task WithASettleWindow_CollectsEveryMachineAndItsName()
    {
        var scan = new FitnessMachineScanner(() => watcher, time, TimeSpan.FromSeconds(3)).ScanAsync(TimeSpan.FromSeconds(10));
        watcher.Send(new BleAdvertisement(1, [FtmsConstants.FitnessMachineService]));
        watcher.Send(new BleAdvertisement(2, [FtmsConstants.FitnessMachineService], "Bike\n\u202E"));
        watcher.Send(new BleAdvertisement(1, [], "Walker"));
        watcher.Send(new BleAdvertisement(3, [], "Headphones"));
        time.Advance(TimeSpan.FromSeconds(3));

        Assert.Equal([new FitnessMachine(1, "Walker"), new FitnessMachine(2, "Bike")], await scan);
    }

    [Fact]
    public async Task WithAPreferredMachine_WaitsForItAndStopsWhenItIsHeard()
    {
        var scan = scanner.ScanAsync(TimeSpan.FromSeconds(10), preferred: 2);
        watcher.Send(new BleAdvertisement(1, [FtmsConstants.FitnessMachineService]));
        Assert.False(scan.IsCompleted);

        watcher.Send(new BleAdvertisement(2, [FtmsConstants.FitnessMachineService]));

        Assert.Equal([1UL, 2UL], (await scan).Select(m => m.Address));
    }

    [Fact]
    public void Label_ShowsTheNameAndAddress()
    {
        Assert.Equal("Walker (A1:B2:C3:D4:E5:F6)", new FitnessMachine(0xA1B2C3D4E5F6, "Walker").Label);
        Assert.Equal("Unnamed machine (00:00:00:00:00:01)", new FitnessMachine(1, "").Label);
    }

    [Fact]
    public async Task AnAdvertisementArrivingWhileStoppingIsIgnored()
    {
        watcher.SentOnStop = new BleAdvertisement(2, [FtmsConstants.FitnessMachineService]);
        var scan = scanner.ScanAsync(TimeSpan.FromSeconds(10));

        watcher.Send(new BleAdvertisement(1, [FtmsConstants.FitnessMachineService]));

        Assert.Equal(1UL, Assert.Single(await scan).Address);
    }

    [Fact]
    public async Task CancellingWhileStoppingKeepsTheResult()
    {
        using var cts = new CancellationTokenSource();
        watcher.OnStop = cts.Cancel;
        var scan = scanner.ScanAsync(TimeSpan.FromSeconds(10), cancellationToken: cts.Token);

        watcher.Send(new BleAdvertisement(1, [FtmsConstants.FitnessMachineService]));

        Assert.Single(await scan);
    }

    [Fact]
    public async Task AScanEndingWhileACallbackIsStillRunningDoesNotThrowInIt()
    {
        using var cts = new CancellationTokenSource();
        var racing = new FitnessMachineScanner(() => watcher, time, TimeSpan.FromSeconds(3)) { CallbackLeftGate = cts.Cancel };
        var scan = racing.ScanAsync(TimeSpan.FromSeconds(10), cancellationToken: cts.Token);

        watcher.Send(new BleAdvertisement(1, [FtmsConstants.FitnessMachineService]));

        Assert.Empty(await scan);
    }
}
