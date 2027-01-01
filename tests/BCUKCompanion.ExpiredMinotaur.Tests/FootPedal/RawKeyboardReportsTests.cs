using BCUKCompanion.ExpiredMinotaur.FootPedal;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.FootPedal;

public sealed class RawKeyboardReportsTests
{
    private string path = @"\\?\HID#VID_1#7#{x}";
    private int reads;

    private RawKeyboardReports Reports() => new(_ =>
    {
        reads++;
        return path;
    });

    [Fact]
    public void A_key_carries_its_model_direction_and_unit()
    {
        var reports = Reports();
        Assert.Equal(new KeyChange("VID_1", 66, true, 5), reports.Read(1, 66, 0, 5));
        Assert.Equal(new KeyChange("VID_1", 66, false, 5), reports.Read(1, 66, 1, 5));
        Assert.Equal(1, reads);
    }

    [Theory]
    [InlineData(0, 66, 5)]
    [InlineData(1, 255, 5)]
    [InlineData(1, 66, 0)]
    public void Other_input_filler_and_typed_keys_are_dropped(int type, int key, int device) =>
        Assert.Null(Reports().Read((uint)type, (ushort)key, 0, device));

    [Fact]
    public void A_failed_read_is_dropped_and_tried_again()
    {
        var reports = Reports();
        path = string.Empty;
        Assert.Null(reports.Read(1, 66, 0, 5));
        path = "a#VID_2";
        Assert.Equal("VID_2", reports.Read(1, 66, 0, 5)?.DeviceId);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void A_device_change_forgets_that_devices_model_and_says_if_it_left(int change, bool removed)
    {
        var reports = Reports();
        reports.Read(1, 66, 0, 5);
        Assert.Equal(removed, reports.DeviceChanged(change, 5));
        reports.Read(1, 66, 0, 5);
        Assert.Equal(2, reads);
    }

    [Fact]
    public void Another_device_changing_keeps_a_held_pedals_release()
    {
        var reports = Reports();
        reports.Read(1, 66, 0, 5);
        reports.DeviceChanged(1, 7);
        path = string.Empty;
        Assert.Equal(new KeyChange("VID_1", 66, false, 5), reports.Read(1, 66, 1, 5));
    }
}
