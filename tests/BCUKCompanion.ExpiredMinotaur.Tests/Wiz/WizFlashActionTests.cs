using System.Collections.Concurrent;
using System.Diagnostics;
using BCUKCompanion.ExpiredMinotaur.Wiz;
using BCUKCompanion.ExpiredMinotaur.Tests.Wiz.Effects;
using BCUKCompanion.ExpiredMinotaur.Wiz.Actions;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.Wiz;

public sealed class WizFlashActionTests
{
    private const string Success = """{"result":{"success":true}}""";
    private const string Off = """{"method":"setPilot","params":{"state":false}}""";
    private const string Red = """{"method":"setPilot","params":{"state":true,"r":255,"g":0,"b":0}}""";

    private static WizDevice Light(string ip = "127.0.0.1", bool color = true, bool temperature = true) =>
        new(Guid.NewGuid(), "Desk", ip, WizDeviceType.Light, color, temperature, true);

    private static WizDevice Plug() => new(Guid.NewGuid(), "Fan", "127.0.0.1", WizDeviceType.Plug, false, false, false);

    private static IReadOnlyList<string> Errors(WizFlashAction action, WizDevice device)
    {
        action.DeviceId = device.Id;
        return action.Validate(new WizActionContext(new WizClient(), [device]));
    }

    private static async Task<(bool Ok, string[] Requests)> RunAsync(WizFlashAction action, WizDeviceType type = WizDeviceType.Light)
    {
        using var fake = new FakeWizDevice((_, _) => Success);
        var device = Light(fake.IpAddress) with { DeviceType = type };
        action.DeviceId = device.Id;

        // A clock that only moves when waited on, so no frame is ever overdue and dropped.
        var client = fake.CreateClient(new SteppingTimeProvider());
        var ok = await action.ExecuteAsync(new WizActionContext(client, [device]), CancellationToken.None);

        await fake.DrainAsync();
        return (ok, [.. fake.Requests]);
    }

    private static WizFlashAction Short() =>
        new() { Color = new(255, 0, 0), Rate = 3, DurationSeconds = 0.5, End = WizFlashEnd.Off };

    private const string Previous = """{"method":"setPilot","params":{"state":true,"dimming":40,"temp":2700}}""";

    // A device that reports the state above until it's flashed.
    private static FakeWizDevice Readable() => new((request, _) => request.Contains("getPilot")
        ? """{"result":{"state":true,"sceneId":0,"temp":2700,"dimming":40}}"""
        : Success);

    [Fact]
    public async Task Execute_FlashesTheColourThenTurnsOff()
    {
        var (ok, requests) = await RunAsync(Short());

        Assert.True(ok);
        Assert.Equal([Red, Off, Red, Off], requests.Take(4));
        // The final state is resent if its reply is slow.
        Assert.All(requests.Skip(4), r => Assert.Equal(Off, r));
    }

    [Fact]
    public async Task Execute_CanLeaveTheLightOnTheColour()
    {
        var action = Short();
        action.End = WizFlashEnd.FlashColor;

        var (ok, requests) = await RunAsync(action);

        Assert.True(ok);
        Assert.Equal(Red, requests[^1]);
    }

    [Fact]
    public async Task Execute_ByDefault_ReadsTheStateFirstAndRestoresItAfterwards()
    {
        using var fake = Readable();
        var device = Light(fake.IpAddress);
        var action = new WizFlashAction { DeviceId = device.Id, Color = new(255, 0, 0), Rate = 3, DurationSeconds = 0.5 };
        var client = fake.CreateClient(new SteppingTimeProvider());

        Assert.True(await action.ExecuteAsync(new WizActionContext(client, [device]), CancellationToken.None));

        await fake.DrainAsync();
        var requests = fake.Requests.ToArray();
        Assert.Contains("getPilot", requests[0]);
        Assert.Equal([Red, Off, Red], requests.Skip(1).Take(3));
        Assert.Equal(Previous, requests[^1]);
    }

    [Fact]
    public async Task Execute_Cancelled_RestoresThePreviousState()
    {
        using var cancel = new CancellationTokenSource();
        using var fake = Readable();
        fake.AfterReply = _ =>
        {
            if (fake.Requests.Count > 1)
            {
                cancel.Cancel();
            }
        };
        var device = Light(fake.IpAddress);
        var action = new WizFlashAction { DeviceId = device.Id, DurationSeconds = 30 };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => action
            .ExecuteAsync(new WizActionContext(fake.CreateClient(), [device]), cancel.Token)
            .WaitAsync(TimeSpan.FromSeconds(10)));

        await fake.DrainAsync();
        Assert.Equal(Previous, fake.Requests.Last());
    }

    [Fact]
    public async Task Execute_CancelledWhileReadingTheState_SendsNothing()
    {
        using var cancel = new CancellationTokenSource();
        using var fake = new FakeWizDevice((_, _) => null);
        fake.AfterReply = _ => cancel.Cancel();
        var device = Light(fake.IpAddress);
        var action = new WizFlashAction { DeviceId = device.Id };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => action
            .ExecuteAsync(new WizActionContext(fake.CreateClient(), [device]), cancel.Token)
            .WaitAsync(TimeSpan.FromSeconds(10)));

        await fake.DrainAsync();
        Assert.All(fake.Requests, r => Assert.Contains("getPilot", r));
    }

    [Theory]
    [InlineData("""{"result":{"dimming":10}}""")]
    [InlineData(null)]
    public async Task Execute_WhenTheStateCannotBeRead_TurnsOffAfterwards(string? reply)
    {
        using var fake = new FakeWizDevice((request, _) => request.Contains("getPilot") ? reply : Success);
        var device = Light(fake.IpAddress);
        var action = new WizFlashAction { DeviceId = device.Id, Rate = 3, DurationSeconds = 0.5 };
        var client = fake.CreateClient(new SteppingTimeProvider());

        Assert.True(await action.ExecuteAsync(new WizActionContext(client, [device]), CancellationToken.None));

        await fake.DrainAsync();
        Assert.Equal(Off, fake.Requests.Last());
    }

    [Fact]
    public async Task Execute_WhenTheStateCannotBeRead_LogsWhy()
    {
        using var listener = new CollectingListener();
        Trace.Listeners.Add(listener);
        try
        {
            using var fake = new FakeWizDevice((request, _) => request.Contains("getPilot")
                ? """{"result":{"dimming":10}}"""
                : Success);
            var device = Light(fake.IpAddress) with { Name = "Unreadable" };
            var action = new WizFlashAction { DeviceId = device.Id, Rate = 3, DurationSeconds = 0.3 };
            var client = fake.CreateClient(new SteppingTimeProvider());

            Assert.True(await action.ExecuteAsync(new WizActionContext(client, [device]), CancellationToken.None));

            Assert.Contains(listener.Lines, line => line.Contains("'Unreadable'") && line.Contains("whether it's on"));
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }
    }

    private sealed class CollectingListener : TraceListener
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message) => Lines.Enqueue(message ?? string.Empty);
    }

    [Fact]
    public async Task Execute_ReplacingARunningFlash_RestoresTheStateFromBeforeBoth()
    {
        var shown = """{"state":true,"sceneId":0,"temp":2700,"dimming":40}""";
        var flashing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Reports whatever was last set, as a real bulb does.
        using var fake = new FakeWizDevice((request, _) =>
        {
            if (request.Contains("getPilot"))
            {
                return "{\"result\":" + shown + "}";
            }

            shown = request[request.IndexOf("\"params\":", StringComparison.Ordinal)..][9..^1];
            flashing.TrySetResult();
            return Success;
        });
        var client = fake.CreateClient();
        var device = Light(fake.IpAddress);
        var context = new WizActionContext(client, [device]);
        var first = new WizFlashAction { DeviceId = device.Id, Color = new(255, 0, 0), DurationSeconds = 30 }
            .ExecuteAsync(context, CancellationToken.None);
        await flashing.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var second = new WizFlashAction { DeviceId = device.Id, Rate = 3, DurationSeconds = 0.5 };
        Assert.True(await second.ExecuteAsync(context, CancellationToken.None));
        Assert.True(await first.WaitAsync(TimeSpan.FromSeconds(5)));

        await fake.DrainAsync();
        Assert.Equal(Previous, fake.Requests.Last());
    }

    [Fact]
    public async Task Execute_OnAPlug_OnlySwitches()
    {
        var (ok, requests) = await RunAsync(Short(), WizDeviceType.Plug);

        Assert.True(ok);
        Assert.Equal("""{"method":"setPilot","params":{"state":true}}""", requests[0]);
        Assert.Equal(Off, requests[1]);
        Assert.DoesNotContain(Red, requests);
    }

    [Fact]
    public async Task Execute_FailsWhenTheFinalStateIsNotConfirmed()
    {
        using var fake = new FakeWizDevice((_, _) => null);
        var device = Light(fake.IpAddress);
        var action = Short();
        action.DeviceId = device.Id;

        Assert.False(await action.ExecuteAsync(new WizActionContext(fake.CreateClient(), [device]), CancellationToken.None));
    }

    [Fact]
    public async Task Execute_Cancelled_TurnsTheLightToItsFinalStateAndThrows()
    {
        using var cancel = new CancellationTokenSource();
        using var fake = new FakeWizDevice((_, _) => Success);
        fake.AfterReply = _ => cancel.Cancel();
        var device = Light(fake.IpAddress);
        var action = new WizFlashAction { DeviceId = device.Id, DurationSeconds = 30, End = WizFlashEnd.Off };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => action
            .ExecuteAsync(new WizActionContext(fake.CreateClient(), [device]), cancel.Token)
            .WaitAsync(TimeSpan.FromSeconds(10)));

        await fake.DrainAsync();
        Assert.Equal(Off, fake.Requests.Last());
    }

    [Fact]
    public async Task StopEffects_EndsARunningFlashWithItsFinalState()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fake = new FakeWizDevice((_, _) => Success);
        fake.AfterReply = _ => started.TrySetResult();
        var client = fake.CreateClient();
        var device = Light(fake.IpAddress);
        var action = new WizFlashAction { DeviceId = device.Id, DurationSeconds = 30, End = WizFlashEnd.Off };
        var running = action.ExecuteAsync(new WizActionContext(client, [device]), CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Program.StopEffects(client);

        Assert.True(await running.WaitAsync(TimeSpan.FromSeconds(5)));
        await fake.DrainAsync();
        Assert.Equal(Off, fake.Requests.Last());
    }

    [Fact]
    public void Validate_AcceptsColourTemperatureOrNeither()
    {
        Assert.Empty(Errors(new() { Color = new(1, 2, 3) }, Light()));
        Assert.Empty(Errors(new() { Temperature = 2700 }, Light()));
        Assert.Empty(Errors(new(), Light(color: false, temperature: false)));
    }

    [Fact]
    public void Validate_IgnoresColourOnAPlug() =>
        Assert.Empty(Errors(new() { Color = new(1, 2, 3), Temperature = 1 }, Plug()));

    [Fact]
    public void Validate_RejectsWhatTheLightCannotShow()
    {
        var dim = Light(color: false, temperature: false);

        Assert.Equal(["Desk does not support color."], Errors(new() { Color = new(1, 2, 3) }, dim));
        Assert.Equal(["Desk does not support color temperature."], Errors(new() { Temperature = 2700 }, dim));
        Assert.Equal(["Color temperature must be between 2200K and 6500K."], Errors(new() { Temperature = 100 }, Light()));
        Assert.Equal(
            ["Choose a color or a color temperature, not both."],
            Errors(new() { Color = new(1, 2, 3), Temperature = 2700 }, Light()));
    }

    [Theory]
    [InlineData(0, 5, "Flash rate must be between 0.1 and 3.3 per second.")]
    [InlineData(4, 5, "Flash rate must be between 0.1 and 3.3 per second.")]
    [InlineData(double.NaN, 5, "Flash rate must be between 0.1 and 3.3 per second.")]
    [InlineData(1, 0.1, "Flash duration must be between 0.15 and 60 seconds.")]
    [InlineData(1, 61, "Flash duration must be between 0.15 and 60 seconds.")]
    [InlineData(3, 40, "Too many flashes: lower the rate or the duration to at most 100 flashes.")]
    public void Validate_RejectsTimingOutsideTheEngineLimits(double rate, double seconds, string error) =>
        Assert.Equal([error], Errors(new() { Rate = rate, DurationSeconds = seconds }, Light()));

    [Fact]
    public void Validate_RejectsAnUnknownEndState() =>
        Assert.Equal(["Choose what the flash leaves the device showing."], Errors(new() { End = (WizFlashEnd)7 }, Light()));

    [Fact]
    public void ANewFlash_RestoresThePreviousState() => Assert.Equal(WizFlashEnd.RestorePrevious, new WizFlashAction().End);

    [Fact]
    public void Describe_NamesColourRateDurationAndEnd()
    {
        var device = Light();
        var context = new WizActionContext(new WizClient(), [device]);

        Assert.Equal("Desk: Flash (255,0,0) 3/s for 0.5s, then off", With(Short()).Describe(context));
        Assert.Equal(
            "Desk: Flash 2700K 1/s for 5s, then on",
            With(new() { Temperature = 2700, End = WizFlashEnd.FlashColor }).Describe(context));
        Assert.Equal("Desk: Flash 1/s for 5s, then restore", With(new()).Describe(context));

        WizFlashAction With(WizFlashAction action)
        {
            action.DeviceId = device.Id;
            return action;
        }
    }

    [Theory]
    [InlineData(WizFlashEnd.Off)]
    [InlineData(WizFlashEnd.RestorePrevious)]
    public void Config_KeepsTheSavedEndState(WizFlashEnd end)
    {
        using var temp = new TempActionsStore();
        temp.Store.Save(new ActionsConfig { Mappings = [new("Flash", [new WizFlashAction { End = end }])] });

        var loaded = Assert.IsType<WizFlashAction>(Assert.Single(Assert.Single(temp.Store.Load().Mappings).Actions));

        Assert.Equal(end, loaded.End);
    }

    [Fact]
    public void Config_RoundTripsAFlash()
    {
        using var temp = new TempActionsStore();
        var flash = new WizFlashAction { Color = new(9, 8, 7), Rate = 2.5, DurationSeconds = 3, End = WizFlashEnd.FlashColor };
        var config = new ActionsConfig { Mappings = [new("Flash", [flash])] };

        temp.Store.Save(config);
        var loaded = Assert.IsType<WizFlashAction>(Assert.Single(Assert.Single(temp.Store.Load().Mappings).Actions));

        Assert.Equal(new WizRgb(9, 8, 7), loaded.Color);
        Assert.Null(loaded.Temperature);
        Assert.Equal((2.5, 3, WizFlashEnd.FlashColor), (loaded.Rate, loaded.DurationSeconds, loaded.End));
        Assert.Contains("\"FlashColor\"", File.ReadAllText(temp.Store.ConfigFilePath));
    }
}
