using System.Net;
using System.Net.Sockets;
using System.Text;
using BCUKCompanion.ExpiredMinotaur.Wiz;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.Wiz;

public sealed class WizClientTests
{
    private const string Success = """{"method":"setPilot","result":{"success":true}}""";

    private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(600);

    [Fact]
    public async Task FakeDevice_DrainAsync_WaitsForRequestsStillQueued()
    {
        // A device that's slow to answer, so the later datagrams are still unread when the sends return.
        using var device = new FakeWizDevice((_, _) =>
        {
            Thread.Sleep(100);
            return null;
        });
        var to = new IPEndPoint(IPAddress.Loopback, device.Port);
        for (var i = 0; i < 3; i++)
        {
            device.Send("request", to);
        }

        await device.DrainAsync();

        Assert.Equal(3, device.Requests.Count);
    }

    [Fact]
    public async Task SendPilotAsync_SendsOneDatagramWithoutWaitingForAReply()
    {
        using var device = new FakeWizDevice((_, _) => null);

        Assert.True(await device.CreateClient().SendPilotAsync(device.IpAddress, new { state = true }));
        await device.DrainAsync();

        Assert.Equal("""{"method":"setPilot","params":{"state":true}}""", Assert.Single(device.Requests));
    }

    [Fact]
    public async Task SendPilotAsync_ReportsAnInvalidAddress()
    {
        Assert.False(await new WizClient().SendPilotAsync("not an address", new { state = true }));
    }

    [Fact]
    public async Task SetPilotAsync_SendsSetPilotWithTheParams_AndReportsSuccess()
    {
        using var device = new FakeWizDevice((_, _) => Success);

        // A long timeout gives each attempt time for the reply, so a slow runner doesn't resend.
        var ok = await device.CreateClient().SetPilotAsync(device.IpAddress, new { state = true }, TimeSpan.FromSeconds(15));

        Assert.True(ok);
        Assert.Equal("""{"method":"setPilot","params":{"state":true}}""", Assert.Single(device.Requests));
    }

    [Fact]
    public async Task SetPilotAsync_ReportsAnErrorReplyAsFailure()
    {
        using var device = new FakeWizDevice((_, _) => """{"error":{"code":-32600}}""");

        Assert.False(await device.CreateClient().SetPilotAsync(device.IpAddress, new { state = true }));
    }

    [Fact]
    public async Task SetPilotAsync_ResendsUntilTheDeviceReplies()
    {
        using var device = new FakeWizDevice((_, number) => number < 3 ? null : Success);

        var ok = await device.CreateClient().SetPilotAsync(device.IpAddress, new { state = false }, TimeSpan.FromSeconds(3));

        Assert.True(ok);
        await device.DrainAsync();
        Assert.Equal(3, device.Requests.Count);
    }

    [Fact]
    public async Task SetPilotAsync_FailsAfterThreeUnansweredAttempts()
    {
        using var device = new FakeWizDevice((_, _) => null);

        var ok = await device.CreateClient().SetPilotAsync(device.IpAddress, new { state = true }, ShortTimeout);

        Assert.False(ok);
        await device.DrainAsync();
        Assert.Equal(3, device.Requests.Count);
    }

    [Fact]
    public async Task SetPilotAsync_RejectsAnInvalidAddressWithoutSending()
    {
        using var device = new FakeWizDevice((_, _) => Success);

        Assert.False(await device.CreateClient().SetPilotAsync("not an ip", new { state = true }, ShortTimeout));
        await device.DrainAsync();
        Assert.Empty(device.Requests);
    }

    [Fact]
    public async Task SetPilotAsync_ReturnsFalseWhenCancelled()
    {
        using var device = new FakeWizDevice((_, _) => null);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var ok = await device.CreateClient().SetPilotAsync(device.IpAddress, new { state = true }, TimeSpan.FromSeconds(30), cts.Token);

        Assert.False(ok);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Took {watch.Elapsed} to stop; the timeout was 30s.");
    }

    [Fact]
    public async Task SetPilotAsync_SendsWhileTheTokenIsNotCancelled()
    {
        using var device = new FakeWizDevice((_, _) => Success);
        using var cts = new CancellationTokenSource();

        Assert.True(await device.CreateClient().SetPilotAsync(device.IpAddress, new { state = true }, TimeSpan.FromSeconds(15), cts.Token));
        Assert.NotEmpty(device.Requests);
        Assert.All(device.Requests, r => Assert.Contains("setPilot", r));
    }

    [Fact]
    public async Task SetPilotAsync_IgnoresADatagramFromAnotherHost()
    {
        // The stray reply comes from 127.0.0.2, another loopback address, before the device's own.
        using var stray = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 0));
        using var device = new FakeWizDevice((_, _) => null);
        device.AfterReply = client =>
        {
            stray.Send(Encoding.UTF8.GetBytes("""{"error":{}}"""), client);
            Thread.Sleep(50);
            device.Send(Success, client);
        };

        Assert.True(await device.CreateClient().SetPilotAsync(device.IpAddress, new { state = true }, TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task GetPilotAsync_ReturnsTheDevicesState()
    {
        using var device = new FakeWizDevice((_, _) => """{"result":{"state":true,"dimming":40}}""");

        var status = await device.CreateClient().GetPilotAsync(device.IpAddress, TimeSpan.FromSeconds(15));

        Assert.Equal(new WizPilotStatus(true, 40, null, null, null, null), status);
        Assert.Equal("""{"method":"getPilot","params":{}}""", Assert.Single(device.Requests));
    }

    [Fact]
    public async Task GetPilotAsync_ReturnsNullWhenTheDeviceNeverReplies()
    {
        using var device = new FakeWizDevice((_, _) => null);

        Assert.Null(await device.CreateClient().GetPilotAsync(device.IpAddress, ShortTimeout));
    }

    [Fact]
    public async Task DiscoverAsync_YieldsEachDeviceOnce_SkippingUnreadableReplies()
    {
        using var device = new FakeWizDevice((_, _) => """{"result":{"moduleName":"ESP25_SHRGB_01"}}""");
        device.AfterReply = client =>
        {
            device.Send("""{"result":{"moduleName":"ESP25_SHRGB_01"}}""", client); // a repeat from the same address
        };
        using var other = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.3"), 0));
        using var noModule = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.4"), 0));
        var previous = device.AfterReply;
        device.AfterReply = client =>
        {
            previous(client);
            other.Send(Encoding.UTF8.GetBytes("not json"), client);
            noModule.Send(Encoding.UTF8.GetBytes("""{"result":{}}"""), client);
        };

        var found = new List<WizDiscoveredDevice>();
        await foreach (var d in device.CreateClient().DiscoverAsync(TimeSpan.FromMilliseconds(800)))
        {
            found.Add(d);
        }

        Assert.Equal([new WizDiscoveredDevice("127.0.0.1", "ESP25_SHRGB_01")], found);
        Assert.All(device.Requests, r => Assert.Equal("""{"method":"getSystemConfig","params":{}}""", r));
        Assert.NotEmpty(device.Requests);
    }

    [Fact]
    public async Task DiscoverAsync_YieldsADeviceWhoseValidReplyFollowsAnInvalidOne_Once()
    {
        using var device = new FakeWizDevice((_, _) => "not json");
        device.AfterReply = client =>
        {
            device.Send("""{"result":{"moduleName":"ESP25_SHRGB_01"}}""", client);
            device.Send("""{"result":{"moduleName":"ESP25_SHRGB_01"}}""", client); // a repeat
        };

        var found = new List<WizDiscoveredDevice>();
        await foreach (var d in device.CreateClient().DiscoverAsync(TimeSpan.FromMilliseconds(800)))
        {
            found.Add(d);
        }

        Assert.Equal([new WizDiscoveredDevice("127.0.0.1", "ESP25_SHRGB_01")], found);
    }

    [Fact]
    public async Task DiscoverAsync_EndsEarlyWhenCancelled()
    {
        using var device = new FakeWizDevice((_, _) => null);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var found = new List<WizDiscoveredDevice>();
        await foreach (var d in device.CreateClient().DiscoverAsync(TimeSpan.FromSeconds(30), cts.Token))
        {
            found.Add(d);
        }

        Assert.Empty(found);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Took {watch.Elapsed} to stop; the window was 30s.");
    }

    [Fact]
    public async Task DiscoverAsync_YieldsNothingWhenTheRequestCantBeSent()
    {
        // An IPv6 address can't be reached from the IPv4 socket discovery sends from.
        var client = new WizClient(38899, IPAddress.IPv6Loopback);

        var found = new List<WizDiscoveredDevice>();
        await foreach (var d in client.DiscoverAsync(TimeSpan.FromMilliseconds(200)))
        {
            found.Add(d);
        }

        Assert.Empty(found);
    }

    private const string SystemConfigReply = """{"result":{"moduleName":"ESP25_SHRGB_01"}}""";

    private static async Task<List<WizDiscoveredDevice>> Discover(WizClient client, TimeSpan window)
    {
        var found = new List<WizDiscoveredDevice>();
        await foreach (var d in client.DiscoverAsync(window))
        {
            found.Add(d);
        }

        return found;
    }

    [Fact]
    public async Task DiscoverAsync_FindsADeviceWhoseFirstRequestWasDropped()
    {
        using var device = new FakeWizDevice((_, n) => n == 1 ? null : SystemConfigReply);
        var client = new WizClient(device.Port, () => [IPAddress.Loopback], TimeSpan.FromMilliseconds(100));

        var found = await Discover(client, TimeSpan.FromMilliseconds(1000));

        Assert.Equal([new WizDiscoveredDevice("127.0.0.1", "ESP25_SHRGB_01")], found);
    }

    [Fact]
    public async Task DiscoverAsync_ResendsTheRequestDuringTheWindow()
    {
        using var device = new FakeWizDevice((_, _) => null);
        var waits = new List<TimeSpan>();
        var client = new WizClient(device.Port, () => [IPAddress.Loopback], TimeSpan.FromSeconds(1))
        {
            DiscoveryResendDelay = (interval, _) =>
            {
                waits.Add(interval);
                return Task.CompletedTask;
            },
        };

        // A generous window, so a stalled sender still gets all its requests out.
        await Discover(client, TimeSpan.FromSeconds(3));

        await device.DrainAsync();
        Assert.Equal(3, device.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)], waits);
    }

    [Fact]
    public async Task DiscoverAsync_SendsEachTargetItsOwnRequests_AndYieldsEachAnsweringDevice()
    {
        // Two devices on the same port but different loopback addresses stand in for two networks.
        // Each drops its first request, so both are only found if each target is resent to.
        using var first = new FakeWizDevice((_, n) => n == 1 ? null : SystemConfigReply, IPAddress.Parse("127.0.0.1"));
        using var second = new FakeWizDevice((_, n) => n == 1 ? null : SystemConfigReply, IPAddress.Parse("127.0.0.2"), first.Port);
        var client = new WizClient(first.Port, () => [IPAddress.Parse("127.0.0.1"), IPAddress.Parse("127.0.0.2")], TimeSpan.FromSeconds(1))
        {
            DiscoveryResendDelay = (_, _) => Task.CompletedTask,
        };

        // A generous window: on a busy machine the replies can run late.
        var found = await Discover(client, TimeSpan.FromSeconds(3));

        // The listeners record on their own tasks, so they can lag behind the end of the window.
        await first.DrainAsync();
        await second.DrainAsync();
        Assert.Equal(3, first.Requests.Count);
        Assert.Equal(3, second.Requests.Count);
        Assert.Equal(["127.0.0.1", "127.0.0.2"], found.Select(d => d.IpAddress).Order());
    }

    [Fact]
    public async Task DiscoverAsync_YieldsADeviceReachedByTwoTargetsOnlyOnce()
    {
        // The first round (one request per target) is dropped, so the device is only found if it's resent to.
        using var device = new FakeWizDevice((_, n) => n <= 2 ? null : SystemConfigReply);
        // Every answer is sent twice, so a repeat from the same address arrives however few requests get through.
        device.AfterReply = sender =>
        {
            if (device.Requests.Count > 2)
            {
                device.Send(SystemConfigReply, sender);
            }
        };
        var client = new WizClient(device.Port, () => [IPAddress.Loopback, IPAddress.Loopback], TimeSpan.FromSeconds(1))
        {
            DiscoveryResendDelay = (_, _) => Task.CompletedTask,
        };

        // A generous window: on a busy machine the replies can run late.
        var found = await Discover(client, TimeSpan.FromSeconds(3));

        await device.DrainAsync();
        Assert.Equal(6, device.Requests.Count);
        Assert.Single(found);
    }

    [Fact]
    public void DiscoveryNetworkCount_IsTheNumberOfTargets()
    {
        var client = new WizClient(38899, () => [IPAddress.Loopback, IPAddress.Broadcast, IPAddress.Parse("192.168.1.255")], TimeSpan.Zero);

        Assert.Equal(3, client.DiscoveryNetworkCount);
    }

    [Fact]
    public async Task DiscoverAsync_WithAnAlreadyCancelledToken_YieldsNothing()
    {
        using var device = new FakeWizDevice((_, _) => SystemConfigReply);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var found = new List<WizDiscoveredDevice>();
        await foreach (var d in device.CreateClient().DiscoverAsync(TimeSpan.FromSeconds(5), cts.Token))
        {
            found.Add(d);
        }

        Assert.Empty(found);
    }
}
