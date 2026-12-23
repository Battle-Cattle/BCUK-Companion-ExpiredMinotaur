using Xunit;
using System.Net;
using BCUKCompanion.ExpiredMinotaur.Wiz.Effects;

namespace BCUKCompanion.ExpiredMinotaur.Tests.Wiz.Effects;

public sealed class WizEffectRunnerTests
{
    private const string Success = """{"result":{"success":true}}""";
    private const string On = """{"method":"setPilot","params":{"state":true,"dimming":10}}""";
    private const string Off = """{"method":"setPilot","params":{"state":false}}""";
    private const string Final = """{"method":"setPilot","params":{"state":true,"dimming":90}}""";

    private readonly SteppingTimeProvider clock = new();

    private static TimeSpan Ms(int ms) => TimeSpan.FromMilliseconds(ms);

    /// <summary>On and off in turn, 200 ms each.</summary>
    private static WizEffect Blink(int frames = 4) => new(
        [.. Enumerable.Range(0, frames).Select(i => new WizTimedFrame(
            Ms(i * 200), i % 2 == 0 ? new WizFrame(true, Dimming: 10) : new WizFrame(false)))],
        Ms(frames * 200),
        new WizFrame(true, Dimming: 90));

    private WizEffectRunner Runner(FakeWizDevice device) => new(device.CreateClient(), clock);

    [Fact]
    public async Task RunAsync_SendsEachFrameOnSchedule_ThenTheFinalState()
    {
        using var device = new FakeWizDevice((_, _) => Success);

        var outcome = await Runner(device).RunAsync(device.IpAddress, Blink());

        Assert.Equal(WizEffectOutcome.Completed, outcome);
        Assert.Equal([On, Off, On, Off, Final], device.Requests);
        Assert.Equal([Ms(200), Ms(200), Ms(200), Ms(200)], clock.Waits);
    }

    [Fact]
    public async Task RunAsync_DropsAFrameThatsOverdue()
    {
        using var device = new FakeWizDevice((_, _) => Success);
        clock.Lag = wait => wait == 1 ? Ms(250) : TimeSpan.Zero;

        await Runner(device).RunAsync(device.IpAddress, Blink());

        // The second frame (off) was due at 200 ms and the clock reached 450 ms, past the third's time.
        Assert.Equal([On, On, Off, Final], device.Requests);
    }

    [Fact]
    public async Task RunAsync_WhenCancelled_StillSendsTheFinalState()
    {
        using var device = new FakeWizDevice((_, _) => Success);
        using var cancel = new CancellationTokenSource();
        clock.Fires = wait =>
        {
            if (wait < 2)
            {
                return true;
            }

            cancel.Cancel();
            return false;
        };

        var outcome = await Runner(device).RunAsync(device.IpAddress, Blink(), cancel.Token);

        Assert.Equal(WizEffectOutcome.Cancelled, outcome);
        Assert.Equal([On, Off, Final], device.Requests);
    }

    [Fact]
    public async Task RunAsync_WhenAlreadyCancelled_SendsNothing()
    {
        using var device = new FakeWizDevice((_, _) => Success);

        var outcome = await Runner(device).RunAsync(device.IpAddress, Blink(), new CancellationToken(true));
        await device.DrainAsync();

        Assert.Equal(WizEffectOutcome.Cancelled, outcome);
        Assert.Empty(device.Requests);
    }

    [Fact]
    public async Task RunAsync_ReportsAFinalStateTheDeviceRefuses()
    {
        using var device = new FakeWizDevice((_, _) => """{"error":{"code":-32600}}""");

        var outcome = await Runner(device).RunAsync(device.IpAddress, Blink());

        Assert.Equal(WizEffectOutcome.FinalStateNotConfirmed, outcome);
    }

    [Fact]
    public async Task RunAsync_RejectsAnEffectOutsideTheLimits()
    {
        using var device = new FakeWizDevice((_, _) => Success);
        var effect = Blink() with { Duration = TimeSpan.Zero };

        await Assert.ThrowsAsync<ArgumentException>(() => Runner(device).RunAsync(device.IpAddress, effect));
        await device.DrainAsync();

        Assert.Empty(device.Requests);
    }

    [Fact]
    public async Task RunAsync_CancelsTheEffectAlreadyOnTheDevice_AndLetsItFinishFirst()
    {
        using var device = new FakeWizDevice((_, _) => Success);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        clock.Fires = wait =>
        {
            if (wait > 1)
            {
                return true;
            }

            waiting.SetResult();
            return false;
        };
        var runner = Runner(device);

        var first = runner.RunAsync(device.IpAddress, Blink());
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = await runner.RunAsync(device.IpAddress, Blink(2));

        Assert.Equal(WizEffectOutcome.Cancelled, await first);
        Assert.Equal(WizEffectOutcome.Completed, second);
        Assert.Equal([On, Final, On, Off, Final], device.Requests);
    }

    [Fact]
    public async Task RunAsync_CancelledWhileWaitingForThePreviousEffect_SendsNothing()
    {
        using var release = new ManualResetEventSlim();
        var finalArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var device = new FakeWizDevice((request, _) =>
        {
            if (request == Final)
            {
                finalArrived.TrySetResult();
                release.Wait();
            }

            return Success;
        });
        // Long enough that the first run stays pending for as long as the gate is held.
        var runner = new WizEffectRunner(device.CreateClient(), clock) { FinalStateTimeout = TimeSpan.FromMinutes(1) };
        using var cancel = new CancellationTokenSource();

        Task<WizEffectOutcome> first, second;
        try
        {
            first = runner.RunAsync(device.IpAddress, Blink(1));
            await finalArrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
            second = runner.RunAsync(device.IpAddress, Blink(2), cancel.Token);
            cancel.Cancel();

            // The second run must be queued behind the first, or this proves nothing.
            Assert.False(first.IsCompleted);
        }
        finally
        {
            release.Set();
        }

        Assert.Equal(WizEffectOutcome.Cancelled, await second);
        await first;
        await device.DrainAsync();
        Assert.Equal(1, device.Requests.Count(r => r == On));
        Assert.DoesNotContain(Off, device.Requests);
    }

    [Fact]
    public async Task RunAsync_TextThatIsNotAnAddress_ReportsTheFinalStateUnconfirmed()
    {
        using var device = new FakeWizDevice((_, _) => Success);

        var outcome = await Runner(device).RunAsync("not-an-address", Blink(1)).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(WizEffectOutcome.FinalStateNotConfirmed, outcome);
    }

    [Fact]
    public async Task RunAsync_ReplacedWithoutAConfirmedFinalState_CountsAsCancelled()
    {
        var finalArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lit = 0;
        using var device = new FakeWizDevice((request, _) =>
        {
            lit += request == On ? 1 : 0;
            if (request == Final)
            {
                finalArrived.TrySetResult();
            }

            // Nothing from the first effect is answered; the second is.
            return lit > 1 ? Success : null;
        });
        using var replacementIn = new ManualResetEventSlim();
        var runner = new WizEffectRunner(device.CreateClient(), clock)
        {
            FinalStateTimeout = TimeSpan.FromMilliseconds(100),

            // Holds the first run back from finishing until the second has replaced it.
            RunPlayed = () => replacementIn.Wait(TimeSpan.FromSeconds(10)),
        };

        var first = runner.RunAsync(device.IpAddress, Blink(1));
        await finalArrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = runner.RunAsync(device.IpAddress, Blink(1));
        replacementIn.Set();

        Assert.Equal(WizEffectOutcome.Cancelled, await first.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(WizEffectOutcome.Completed, await second.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task RunAsync_ReplacedAfterItsFinalExchange_CountsAsCancelled()
    {
        using var device = new FakeWizDevice((_, _) => null);
        WizEffectRunner? runner = null;
        Task<WizEffectOutcome>? second = null;
        using var cancel = new CancellationTokenSource();
        runner = new WizEffectRunner(device.CreateClient(), clock)
        {
            FinalStateTimeout = TimeSpan.FromMilliseconds(100),
            RunPlayed = () => second ??= runner?.RunAsync(device.IpAddress, Blink(1), cancel.Token),
        };

        var first = await runner.RunAsync(device.IpAddress, Blink(1)).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(WizEffectOutcome.Cancelled, first);
        Assert.NotNull(second);
        await second.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task RunAsync_ReplacedByOneThatWillNotPlay_StaysUnconfirmed()
    {
        using var device = new FakeWizDevice((_, _) => null);
        WizEffectRunner? runner = null;
        Task<WizEffectOutcome>? second = null;
        using var cancel = new CancellationTokenSource();
        var turns = 0;
        runner = new WizEffectRunner(device.CreateClient(), clock)
        {
            FinalStateTimeout = TimeSpan.FromMilliseconds(100),
            RunPlayed = () => second ??= runner?.RunAsync(device.IpAddress, Blink(1), cancel.Token),

            // The newer effect is still alive when the first finishes, and is cancelled as its turn comes.
            RunStarting = () =>
            {
                if (Interlocked.Increment(ref turns) == 2)
                {
                    cancel.Cancel();
                }
            },
        };

        var first = await runner.RunAsync(device.IpAddress, Blink(1)).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(WizEffectOutcome.FinalStateNotConfirmed, first);
        Assert.NotNull(second);
        Assert.Equal(WizEffectOutcome.Cancelled, await second.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task RunAsync_ReplacedByOneThatIsItselfReplaced_CountsAsCancelled()
    {
        using var device = new FakeWizDevice((_, _) => null);
        WizEffectRunner? runner = null;
        Task<WizEffectOutcome>? second = null;
        Task<WizEffectOutcome>? third = null;
        runner = new WizEffectRunner(device.CreateClient(), clock)
        {
            FinalStateTimeout = TimeSpan.FromMilliseconds(100),

            // The second never plays, but the third, which replaces it, does.
            RunPlayed = () =>
            {
                if (second is null)
                {
                    second = runner?.RunAsync(device.IpAddress, Blink(1));
                    third = runner?.RunAsync(device.IpAddress, Blink(1));
                }
            },
        };

        var first = await runner.RunAsync(device.IpAddress, Blink(1)).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(WizEffectOutcome.Cancelled, first);
        Assert.NotNull(second);
        Assert.NotNull(third);
        Assert.Equal(WizEffectOutcome.Cancelled, await second.WaitAsync(TimeSpan.FromSeconds(10)));
        await third.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task RunAsync_AfterStopAll_SendsNothing()
    {
        using var device = new FakeWizDevice((_, _) => Success);
        var runner = Runner(device);
        await runner.StopAllAsync();

        var outcome = await runner.RunAsync(device.IpAddress, Blink(1)).WaitAsync(TimeSpan.FromSeconds(5));

        await device.DrainAsync();
        Assert.Equal(WizEffectOutcome.Cancelled, outcome);
        Assert.Empty(device.Requests);
    }

    [Theory]
    [InlineData("127.1")]
    [InlineData("::ffff:127.0.0.1")]
    public async Task RunAsync_TreatsTwoSpellingsOfAnAddressAsOneDevice(string otherSpelling)
    {
        using var device = new FakeWizDevice((_, _) => Success);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        clock.Fires = wait =>
        {
            if (wait > 1)
            {
                return true;
            }

            waiting.SetResult();
            return false;
        };
        var runner = Runner(device);

        var first = runner.RunAsync("127.0.0.1", Blink());
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = await runner.RunAsync(otherSpelling, Blink(2)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(WizEffectOutcome.Cancelled, await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(WizEffectOutcome.Completed, second);
    }

    [Fact]
    public async Task RunAsync_CancelledWhileSendingTheFinalState_ReportsCancelled()
    {
        using var cancel = new CancellationTokenSource();
        using var device = new FakeWizDevice((request, _) =>
        {
            if (request == Final)
            {
                cancel.Cancel();
            }

            return Success;
        });

        var outcome = await Runner(device).RunAsync(device.IpAddress, Blink(), cancel.Token);

        Assert.Equal(WizEffectOutcome.Cancelled, outcome);
    }

    [Fact]
    public async Task RunAsync_PlaysTheFramesItWasGiven_ThoughTheCallerChangesItsList()
    {
        using var device = new FakeWizDevice((_, _) => Success);
        var effect = Blink(2);
        var frames = effect.Frames.ToList();
        clock.Fires = wait =>
        {
            if (wait == 1)
            {
                frames.Add(new(Ms(200), new WizFrame(true, Dimming: 10)));
            }

            return true;
        };

        await Runner(device).RunAsync(device.IpAddress, effect with { Frames = frames });

        Assert.Equal([On, Off, Final], device.Requests);
    }

    [Fact]
    public async Task RunAsync_LeavesEffectsOnOtherDevicesRunning()
    {
        using var first = new FakeWizDevice((_, _) => Success, IPAddress.Parse("127.0.0.1"));
        using var second = new FakeWizDevice((_, _) => Success, IPAddress.Parse("127.0.0.2"), first.Port);
        var runner = Runner(first);

        var outcomes = await Task.WhenAll(
            runner.RunAsync(first.IpAddress, Blink()), runner.RunAsync(second.IpAddress, Blink()));

        Assert.Equal([WizEffectOutcome.Completed, WizEffectOutcome.Completed], outcomes);
    }
}
