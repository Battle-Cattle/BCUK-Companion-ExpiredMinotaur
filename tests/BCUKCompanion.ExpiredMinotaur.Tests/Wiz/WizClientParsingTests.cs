using BCUKCompanion.ExpiredMinotaur.Wiz;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.Wiz;

public sealed class WizClientParsingTests
{
    [Theory]
    [InlineData("""{"method":"setPilot","env":"pro","result":{"success":true}}""", true)]
    [InlineData("""{"method":"setPilot","result":{"success":false}}""", false)]
    [InlineData("""{"method":"setPilot","result":{}}""", true)] // no success field
    [InlineData("""{"method":"setPilot"}""", true)]
    [InlineData("""{"method":"setPilot","error":{"code":-32600,"message":"Invalid Request"}}""", false)]
    [InlineData("not json", false)]
    [InlineData("""{"result":{"success":"yes"}}""", false)] // not a boolean
    public void ParseSetPilotResponse(string response, bool expected)
    {
        Assert.Equal(expected, WizClient.ParseSetPilotResponse(response));
    }

    [Fact]
    public void ParsePilotStatus_FullReply_ReadsEveryField()
    {
        var status = WizClient.ParsePilotStatus(
            """{"method":"getPilot","result":{"mac":"a8bb50000000","state":true,"dimming":75,"r":255,"g":128,"b":0,"temp":2700}}""");

        Assert.Equal(new WizPilotStatus(true, 75, 255, 128, 0, 2700), status);
    }

    [Fact]
    public void ParsePilotStatus_ReadsSceneAndWhiteChannels()
    {
        var status = WizClient.ParsePilotStatus("""{"result":{"sceneId":4,"speed":120,"c":10,"w":20}}""");

        Assert.Equal(new WizPilotStatus(null, null, null, null, null, null, 4, 120, 10, 20), status);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"4\"")]
    [InlineData("1.5")]
    public void ParsePilotStatus_OddRestoreOnlyFields_KeepTheRestOfTheReply(string odd)
    {
        var status = WizClient.ParsePilotStatus(
            "{\"result\":{\"state\":true,\"sceneId\":" + odd + ",\"speed\":" + odd + ",\"c\":" + odd + ",\"w\":999}}");

        Assert.Equal(new WizPilotStatus(true, null, null, null, null, null), status);
    }

    [Fact]
    public void ParsePilotStatus_PlugWithoutStateField_LeavesStateUnknown()
    {
        var status = WizClient.ParsePilotStatus("""{"method":"getPilot","result":{"mac":"a8bb50000001"}}""");

        Assert.NotNull(status);
        Assert.Null(status.State);
        Assert.Null(status.Dimming);
    }

    [Theory]
    [InlineData("""{"method":"getPilot","error":{"code":-32601}}""")] // no result
    [InlineData("garbage")]
    [InlineData("""{"result":{"state":"on"}}""")] // wrong type
    [InlineData("""{"result":{"r":300}}""")] // out of range for a byte
    public void ParsePilotStatus_UnreadableReply_IsNull(string response)
    {
        Assert.Null(WizClient.ParsePilotStatus(response));
    }

    [Fact]
    public void ParseDiscoveryReply_ReadsTheModuleNameAndMacAddress()
    {
        var device = WizClient.ParseDiscoveryReply(
            "192.168.1.20", System.Text.Encoding.UTF8.GetBytes("""{"result":{"mac":"a8bb50112233","moduleName":"ESP25_SHRGB_01"}}"""));

        Assert.Equal(new WizDiscoveredDevice("192.168.1.20", "ESP25_SHRGB_01", "a8bb50112233"), device);
    }

    [Fact]
    public void ParseDiscoveryReply_KeepsOnlyTheHexDigitsOfTheMac()
    {
        var device = WizClient.ParseDiscoveryReply(
            "192.168.1.20", System.Text.Encoding.UTF8.GetBytes("""{"result":{"mac":"A8:BB:50:11:22:33\n","moduleName":"ESP25_SHRGB_01"}}"""));

        Assert.Equal("A8BB50112233", device?.MacAddress);
    }

    [Theory]
    [InlineData("""{"result":{"moduleName":"ESP25_SHRGB_01"}}""", "ESP25_SHRGB_01")]
    [InlineData("""{"result":{"moduleName":"ESP25_SHRGB_01","mac":42}}""", "ESP25_SHRGB_01")]
    [InlineData("""{"result":{"moduleName":"ESP25_SHRGB_01","mac":""}}""", "ESP25_SHRGB_01")]
    [InlineData("""{"result":{"moduleName":"ESP25_SHRGB_01","mac":"--"}}""", "ESP25_SHRGB_01")]
    [InlineData("""{"result":{"moduleName":"ESP25_SHRGB_01","mac":"a8bb5011223"}}""", "ESP25_SHRGB_01")]
    [InlineData("""{"result":{"moduleName":"ESP25_SHRGB_01","mac":"a8bb5011223g"}}""", "ESP25_SHRGB_01")]
    [InlineData("""{"result":{"moduleName":"ESP25_SHRGB_01","mac":"a8bb50112233\nChoose Yes"}}""", "ESP25_SHRGB_01")]
    [InlineData("""{"result":{"mac":"a8bb50112233"}}""", null)]
    [InlineData("""{"error":{}}""", null)]
    [InlineData("not json", null)]
    public void ParseDiscoveryReply_WithoutAUsableMacOrModule(string reply, string? module)
    {
        var device = WizClient.ParseDiscoveryReply("192.168.1.20", System.Text.Encoding.UTF8.GetBytes(reply));

        Assert.Equal(module, device?.ModuleName);
        Assert.Null(device?.MacAddress);
    }
}
