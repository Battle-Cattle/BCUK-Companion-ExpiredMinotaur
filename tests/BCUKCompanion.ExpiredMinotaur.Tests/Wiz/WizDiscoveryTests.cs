using System.Net;
using BCUKCompanion.ExpiredMinotaur.Wiz;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.Wiz;

public sealed class WizDiscoveryTests
{
    [Theory]
    [InlineData("192.168.1.20", "255.255.255.0", "192.168.1.255")]
    [InlineData("10.0.5.7", "255.255.0.0", "10.0.255.255")]
    [InlineData("172.16.3.130", "255.255.255.128", "172.16.3.255")]
    public void BroadcastAddress_SetsEveryHostBit(string address, string mask, string expected) =>
        Assert.Equal(IPAddress.Parse(expected), WizDiscoveryTargets.BroadcastAddress(IPAddress.Parse(address), IPAddress.Parse(mask)));

    [Fact]
    public void Build_ListsTheLimitedBroadcastThenEachSubnetOnce()
    {
        var mask = IPAddress.Parse("255.255.255.0");
        var targets = WizDiscoveryTargets.Build(
        [
            new(IPAddress.Parse("192.168.1.20"), mask),
            new(IPAddress.Parse("192.168.1.21"), mask), // same subnet as the first
            new(IPAddress.Parse("10.8.0.2"), mask),
        ]);

        Assert.Equal(
            [IPAddress.Broadcast, IPAddress.Parse("192.168.1.255"), IPAddress.Parse("10.8.0.255")],
            targets);
    }

    [Fact]
    public void Build_WithNoAdapters_FallsBackToTheLimitedBroadcast() =>
        Assert.Equal([IPAddress.Broadcast], WizDiscoveryTargets.Build([]));

    [Fact]
    public void ForThisMachine_AlwaysIncludesTheLimitedBroadcast() =>
        Assert.Equal(IPAddress.Broadcast, WizDiscoveryTargets.ForThisMachine()[0]);

    [Theory]
    [InlineData(2, 0, 0, "Scanned 2 networks, but no devices answered. Check the lights are on and on the same network, or add one by IP address.")]
    [InlineData(1, 3, 0, "No new devices found. Scanned 1 network: 3 answered, all already added.")]
    [InlineData(3, 4, 1, "Found 1 new device(s). Scanned 3 networks: 4 answered, 3 already added.")]
    public void Describe_SeparatesNothingAnsweredFromAllAlreadyAdded(int networks, int answered, int added, string expected) =>
        Assert.Equal(expected, WizDiscoveryStatus.Describe(networks, answered, added));
}
