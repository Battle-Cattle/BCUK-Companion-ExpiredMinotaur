namespace BCUKCompanion.ExpiredMinotaur.FootPedal;

/// <summary>Works with Windows device paths such as <c>\\?\HID#VID_3553&amp;PID_B001&amp;MI_00#7&amp;1a2b#{...}</c>.</summary>
internal static class DevicePath
{
    /// <summary>The part that names the model, without the part that changes with the USB port.</summary>
    /// <param name="path">The device's path.</param>
    /// <returns>The id, in upper case; the whole path when it has no such part.</returns>
    public static string ToId(string path)
    {
        var parts = path.Split('#');
        return (parts.Length > 1 ? parts[1] : path).ToUpperInvariant();
    }
}
