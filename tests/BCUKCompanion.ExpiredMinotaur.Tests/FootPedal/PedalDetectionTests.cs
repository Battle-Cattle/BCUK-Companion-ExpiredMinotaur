using BCUKCompanion.ExpiredMinotaur.FootPedal;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.FootPedal;

public sealed class PedalDetectionTests
{
    private readonly FakeInput input = new();
    private readonly List<KeyChange> detected = [];
    private int ended;

    private PedalDetection Start() => new(input, detected.Add, () => ended++);

    private void Press(int key, bool down, string device = "VID_1", nint source = 0) =>
        input.Press(new KeyChange(device, key, down, source));

    [Fact]
    public void Reports_the_first_key_once_it_is_released()
    {
        using var detection = Start();
        Press(66, true);
        Press(66, true);
        Assert.Empty(detected);
        Press(66, false);
        Press(67, true);
        Press(67, false);

        Assert.Equal([new KeyChange("VID_1", 66, false)], detected);
    }

    [Fact]
    public void Ignores_releases_of_keys_already_down_and_unidentified_devices()
    {
        using var detection = Start();
        Press(13, false);
        Press(66, true, string.Empty);
        Press(66, false, string.Empty);
        Press(66, true, source: 1);
        Press(66, false, source: 2);

        Assert.Empty(detected);
    }

    [Fact]
    public void Forgets_the_presses_of_an_unplugged_device()
    {
        using var detection = Start();
        Press(66, true, source: 1);
        input.Remove(1);
        Press(66, false, source: 1);

        Assert.Empty(detected);
    }

    [Fact]
    public void Disposing_closes_the_input_once_and_stops_reporting()
    {
        var detection = Start();
        detection.Dispose();
        detection.Dispose();
        Press(66, true);
        Press(66, false);

        Assert.True(input.Disposed);
        Assert.Equal(1, ended);
        Assert.Empty(detected);
    }
}
