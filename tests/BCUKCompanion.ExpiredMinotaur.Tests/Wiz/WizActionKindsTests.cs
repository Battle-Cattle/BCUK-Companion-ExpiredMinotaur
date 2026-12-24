using BCUKCompanion.ExpiredMinotaur.Wiz;
using BCUKCompanion.ExpiredMinotaur.Wiz.Actions;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.Wiz;

public sealed class WizActionKindsTests
{
    private static readonly string[] State = [WizSaveStateAction.ActionKind, WizRestoreStateAction.ActionKind];

    private static readonly string[] OnOff = [WizTurnOnAction.ActionKind, WizTurnOffAction.ActionKind, WizToggleAction.ActionKind];

    private static WizDevice Light(bool color = false, bool temperature = false, bool dimming = false) =>
        new(Guid.NewGuid(), "Lamp", "192.168.1.30", WizDeviceType.Light, color, temperature, dimming);

    [Fact]
    public void NoDevice_OffersNothing()
    {
        Assert.Empty(WizActionKinds.For(null));
    }

    [Fact]
    public void Plug_OffersOnOffAndFlash()
    {
        var plug = new WizDevice(Guid.NewGuid(), "Fan", "192.168.1.31", WizDeviceType.Plug, true, true, true);

        Assert.Equal([.. OnOff, WizFlashAction.ActionKind, .. State], WizActionKinds.For(plug));
    }

    [Fact]
    public void LightWithNoCapabilities_OffersOnOffAndFlash()
    {
        Assert.Equal([.. OnOff, WizFlashAction.ActionKind, .. State], WizActionKinds.For(Light()));
    }

    [Theory]
    [InlineData(true, false, false, WizSetColorAction.ActionKind)]
    [InlineData(false, true, false, WizSetColorTemperatureAction.ActionKind)]
    [InlineData(false, false, true, WizSetBrightnessAction.ActionKind)]
    public void LightWithOneCapability_OffersOnOffThatSettingAndFlash(bool color, bool temperature, bool dimming, string kind)
    {
        Assert.Equal([.. OnOff, kind, WizFlashAction.ActionKind, .. State], WizActionKinds.For(Light(color, temperature, dimming)));
    }

    [Fact]
    public void FullColorLight_OffersEveryKindInOrder()
    {
        Assert.Equal(WizActionKinds.AllKinds, WizActionKinds.For(Light(true, true, true)));
    }
}
