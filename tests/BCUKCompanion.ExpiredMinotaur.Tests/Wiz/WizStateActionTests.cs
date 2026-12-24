using System.Text.Json;
using BCUKCompanion.ExpiredMinotaur.Wiz;
using BCUKCompanion.ExpiredMinotaur.Wiz.Actions;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.Wiz;

public sealed class WizStateActionTests
{
    private const string Success = """{"result":{"success":true}}""";

    private static (WizActionContext Context, WizDevice Device) ContextFor(FakeWizDevice fake)
    {
        var device = new WizDevice(Guid.NewGuid(), "Desk", fake.IpAddress, WizDeviceType.Light, true, true, true);
        return (new WizActionContext(fake.CreateClient(), [device]), device);
    }

    private static FakeWizDevice Device(Func<string> pilot) =>
        new((request, _) => request.Contains("getPilot") ? "{\"result\":" + pilot() + "}" : Success);

    private static string SentParams(FakeWizDevice fake)
    {
        using var doc = JsonDocument.Parse(fake.Requests.Last(r => r.Contains("setPilot")));
        return doc.RootElement.GetProperty("params").GetRawText();
    }

    [Theory]
    [InlineData(
        """{"state":true,"sceneId":0,"r":255,"g":10,"b":0,"c":0,"w":40,"dimming":60}""",
        """{"state":true,"dimming":60,"r":255,"g":10,"b":0,"c":0,"w":40}""")]
    [InlineData("""{"state":true,"sceneId":0,"temp":2700,"dimming":80}""", """{"state":true,"dimming":80,"temp":2700}""")]
    [InlineData("""{"state":true,"sceneId":4,"speed":120,"dimming":50}""", """{"state":true,"dimming":50,"sceneId":4,"speed":120}""")]
    [InlineData("""{"state":false,"sceneId":0,"temp":2700,"dimming":80}""", """{"state":false}""")]
    [InlineData("""{"state":true}""", """{"state":true}""")]
    public async Task Restore_SendsTheStateThatWasSaved(string saved, string restored)
    {
        var pilot = saved;
        using var fake = Device(() => pilot);
        var (context, device) = ContextFor(fake);

        Assert.True(await new WizSaveStateAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None));
        pilot = """{"state":true,"r":1,"g":2,"b":3}""";
        Assert.True(await new WizRestoreStateAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None));

        Assert.Equal(restored, SentParams(fake));
    }

    [Fact]
    public async Task Restore_WithNothingSaved_SaysSoAndSendsNothing()
    {
        using var fake = Device(() => """{"state":true}""");
        var (context, device) = ContextFor(fake);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new WizRestoreStateAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None));

        Assert.Equal("No saved state for Desk. Run Save state first.", ex.Message);
        await fake.DrainAsync();
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task Slots_AreKeptApart_AndMatchedWithoutCaseOrSpaces()
    {
        var pilot = """{"state":false}""";
        using var fake = Device(() => pilot);
        var (context, device) = ContextFor(fake);

        await new WizSaveStateAction { DeviceId = device.Id, Slot = "Raid" }.ExecuteAsync(context, CancellationToken.None);
        pilot = """{"state":true}""";
        await new WizSaveStateAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None);
        await new WizRestoreStateAction { DeviceId = device.Id, Slot = " raid " }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("""{"state":false}""", SentParams(fake));
    }

    [Theory]
    [InlineData("""{"dimming":10}""")]
    [InlineData(null)]
    public async Task ASaveThatFails_LeavesNothingToRestore(string? unreadable)
    {
        string? pilot = """{"state":true}""";
        using var fake = new FakeWizDevice((_, _) => pilot is null ? null : "{\"result\":" + pilot + "}");
        var (context, device) = ContextFor(fake);
        var save = new WizSaveStateAction { DeviceId = device.Id };
        Assert.True(await save.ExecuteAsync(context, CancellationToken.None));

        pilot = unreadable; // Null drops the request, like a device that is off the network.

        Assert.False(await save.ExecuteAsync(context, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new WizRestoreStateAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None));
    }

    [Fact]
    public void Actions_DescribeTheirSlot_AndSurviveANullOne()
    {
        var plug = new WizDevice(Guid.NewGuid(), "Fan", "192.168.1.22", WizDeviceType.Plug, false, false, false);
        var context = new WizActionContext(new WizClient(), [plug]);
        var save = new WizSaveStateAction { DeviceId = plug.Id, Slot = null! };
        var restore = new WizRestoreStateAction { DeviceId = plug.Id, Slot = "raid" };

        Assert.Equal("Fan: SaveState", save.Describe(context));
        Assert.Equal("Fan: RestoreState (raid)", restore.Describe(context));
        Assert.Empty(save.Validate(context));
        Assert.Empty(restore.Validate(context));
    }
}
