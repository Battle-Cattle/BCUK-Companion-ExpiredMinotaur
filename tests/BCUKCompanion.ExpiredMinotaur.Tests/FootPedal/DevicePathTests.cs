using BCUKCompanion.ExpiredMinotaur.FootPedal;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.FootPedal;

public sealed class DevicePathTests
{
    [Fact]
    public void ToId_ignores_the_usb_port() => Assert.Equal(
        "VID_3553&PID_B001&MI_00", DevicePath.ToId(@"\\?\HID#vid_3553&pid_b001&mi_00#7&1a2b&0&0000#{884b96c3}"));

    [Fact]
    public void ToId_keeps_a_path_without_parts() => Assert.Equal("ODD", DevicePath.ToId("odd"));

    [Theory]
    [InlineData(66, 1, true)]
    [InlineData(255, 1, false)]
    [InlineData(66, 0, false)]
    public void IsRealKey_drops_filler_and_typed_keys(int key, int device, bool real) =>
        Assert.Equal(real, DevicePath.IsRealKey(key, device));
}
