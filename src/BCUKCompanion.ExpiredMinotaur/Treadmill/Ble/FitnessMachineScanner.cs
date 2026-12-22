namespace BCUKCompanion.ExpiredMinotaur.Treadmill.Ble;

/// <summary>Scans BLE advertisements for devices offering the Fitness Machine service (0x1826).</summary>
public sealed class FitnessMachineScanner
{
    private static readonly TimeSpan DefaultSettleWindow = TimeSpan.FromSeconds(3);

    private readonly Func<IAdvertisementWatcher> createWatcher;
    private readonly TimeProvider timeProvider;
    private readonly TimeSpan settleWindow;

    /// <summary>Creates a scanner that uses Windows' BLE advertisement watcher.</summary>
    public FitnessMachineScanner()
        : this(() => new WinRtAdvertisementWatcher(), TimeProvider.System, DefaultSettleWindow)
    {
    }

    /// <summary>Creates a scanner over another watcher and clock, so tests can stand in for the radio.</summary>
    /// <param name="createWatcher">Creates a fresh watcher for each scan.</param>
    /// <param name="timeProvider">The clock the scan's timeout runs on.</param>
    /// <param name="settleWindow">How long to keep listening for other machines after the first; zero stops at the first.</param>
    internal FitnessMachineScanner(Func<IAdvertisementWatcher> createWatcher, TimeProvider timeProvider, TimeSpan settleWindow = default)
    {
        this.createWatcher = createWatcher;
        this.timeProvider = timeProvider;
        this.settleWindow = settleWindow;
    }

    /// <summary>Run by an advertisement callback once it has released the scan's lock, so a test can end the scan there.</summary>
    internal Action? CallbackLeftGate { get; set; }

    /// <summary>
    /// Scans for devices advertising the Fitness Machine service. With no <paramref name="preferred"/>
    /// address it stops a settle window after the first one; with one, it stops as soon as that device
    /// is heard, and otherwise listens for the whole <paramref name="timeout"/>.
    /// </summary>
    /// <param name="timeout">The longest to scan for.</param>
    /// <param name="preferred">The address of the machine used last, or null if there isn't one.</param>
    /// <param name="cancellationToken">Stops the scan early, completing with nothing; an already-cancelled token doesn't start one.</param>
    /// <returns>A task completing with the machines heard, in the order first heard.</returns>
    public Task<IReadOnlyList<FitnessMachine>> ScanAsync(TimeSpan timeout, ulong? preferred = null, CancellationToken cancellationToken = default)
    {
        // Otherwise the watcher would start, and could report a treadmill, before the
        // cancellation registration below gets the chance to end the scan.
        return cancellationToken.IsCancellationRequested
            ? Task.FromResult<IReadOnlyList<FitnessMachine>>([])
            : new Scan(createWatcher(), timeProvider, settleWindow, preferred, CallbackLeftGate).RunAsync(timeout, cancellationToken);
    }

    /// <summary>One scan: what it has heard, and ending it exactly once.</summary>
    /// <param name="watcher">The scan's advertisement watcher.</param>
    /// <param name="timeProvider">The clock the timeout and settle window run on.</param>
    /// <param name="settleWindow">How long to keep listening after the first machine.</param>
    /// <param name="preferred">The address that ends the scan at once, or null.</param>
    /// <param name="callbackLeftGate">See <see cref="CallbackLeftGate"/>.</param>
    private sealed class Scan(
        IAdvertisementWatcher watcher, TimeProvider timeProvider, TimeSpan settleWindow, ulong? preferred, Action? callbackLeftGate)
    {
        private readonly TaskCompletionSource<IReadOnlyList<FitnessMachine>> completion = new();
        private readonly object gate = new();
        private readonly List<ulong> machines = [];
        private readonly Dictionary<ulong, string> names = [];

        // Cancelled once the scan ends, so a scan that finds the treadmill early doesn't leave
        // its timers running for the rest of the window.
        private readonly CancellationTokenSource timers = new();
        private bool finished;

        // Read before the watcher starts: a callback can outlive the scan, and the source is disposed with it.
        private CancellationToken timerToken;

        /// <summary>Starts listening.</summary>
        /// <param name="timeout">The longest to scan for.</param>
        /// <param name="cancellationToken">Ends the scan with nothing.</param>
        /// <returns>A task completing with the machines heard.</returns>
        public Task<IReadOnlyList<FitnessMachine>> RunAsync(TimeSpan timeout, CancellationToken cancellationToken)
        {
            timerToken = timers.Token;
            watcher.Received += OnReceived;
            watcher.Start();
            var registration = cancellationToken.Register(() => Finish(cancelled: true));
            FinishAfter(timeout, timerToken);
            _ = completion.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);
            return completion.Task;
        }

        /// <summary>Ends the scan once a delay has passed, unless it ends first.</summary>
        /// <param name="delay">How long to wait.</param>
        /// <param name="token">Cancelled when the scan ends.</param>
        private void FinishAfter(TimeSpan delay, CancellationToken token) =>
            _ = Task.Delay(delay, timeProvider, token)
                .ContinueWith(_ => Finish(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);

        /// <summary>Notes a machine and its name; the name can arrive in a separate advertisement.</summary>
        /// <param name="sender">The watcher.</param>
        /// <param name="advertisement">The advertisement heard.</param>
        private void OnReceived(object? sender, BleAdvertisement advertisement)
        {
            var offersService = advertisement.ServiceUuids.Contains(FtmsConstants.FitnessMachineService);
            bool isFirst;
            lock (gate)
            {
                if (finished)
                {
                    return;
                }

                isFirst = Note(advertisement, offersService);
            }

            callbackLeftGate?.Invoke();
            if (offersService)
            {
                EndOrSettle(advertisement.BluetoothAddress, isFirst);
            }
        }

        /// <summary>Records an advertisement's name, and its sender if it's a new machine. Call under the gate.</summary>
        /// <param name="advertisement">The advertisement heard.</param>
        /// <param name="offersService">Whether it lists the Fitness Machine service.</param>
        /// <returns>True when this is the first machine heard.</returns>
        private bool Note(BleAdvertisement advertisement, bool offersService)
        {
            var name = FitnessMachine.CleanName(advertisement.LocalName);
            if (name.Length > 0)
            {
                names[advertisement.BluetoothAddress] = name;
            }

            if (!offersService || machines.Contains(advertisement.BluetoothAddress))
            {
                return false;
            }

            machines.Add(advertisement.BluetoothAddress);
            return machines.Count == 1;
        }

        /// <summary>
        /// Ends the scan on hearing the preferred machine; with none preferred, the first machine starts the
        /// settle window, or ends the scan when there is no window.
        /// </summary>
        /// <param name="address">The machine heard.</param>
        /// <param name="isFirst">Whether it's the first one.</param>
        private void EndOrSettle(ulong address, bool isFirst)
        {
            if (address == preferred)
            {
                Finish();
                return;
            }

            if (!isFirst || preferred is not null)
            {
                return;
            }

            if (settleWindow == TimeSpan.Zero)
            {
                Finish();
            }
            else
            {
                FinishAfter(settleWindow, timerToken);
            }
        }

        /// <summary>Stops listening and completes the scan; only the first call does anything.</summary>
        /// <param name="cancelled">True to report nothing.</param>
        private void Finish(bool cancelled = false)
        {
            IReadOnlyList<FitnessMachine> found;
            lock (gate)
            {
                if (finished)
                {
                    return;
                }

                finished = true;
                found = cancelled ? [] : machines.Select(a => new FitnessMachine(a, names.GetValueOrDefault(a, string.Empty))).ToList();
            }

            // Nothing else will complete the scan now: do it even if the radio fails while
            // stopping, or the caller would wait on it forever.
            try
            {
                watcher.Stop();
            }
            finally
            {
                watcher.Received -= OnReceived;
                timers.Cancel();
                timers.Dispose();
                completion.TrySetResult(found);
            }
        }
    }
}
