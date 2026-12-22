namespace BCUKCompanion.ExpiredMinotaur.Treadmill.Ble;

/// <summary>A device a scan found offering the Fitness Machine service.</summary>
/// <param name="Address">Its 48-bit Bluetooth address.</param>
/// <param name="Name">The name it advertises, safe to show; empty when it has none.</param>
public sealed record FitnessMachine(ulong Address, string Name)
{
    private const int MaxNameLength = 40;

    /// <summary>The name and address, as shown when choosing between machines.</summary>
    public string Label => $"{(Name.Length > 0 ? Name : "Unnamed machine")} ({FormatAddress(Address)})";

    /// <summary>An advertised name made safe to show: it is free text from any nearby device.</summary>
    /// <param name="name">The advertised name, or null.</param>
    /// <returns>It without control or formatting characters, cut to 40 characters.</returns>
    internal static string CleanName(string? name) =>
        new((name ?? string.Empty)
            .Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) is not (System.Globalization.UnicodeCategory.Format
                or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator))
            .Take(MaxNameLength)
            .ToArray());

    /// <summary>Writes a Bluetooth address the usual way.</summary>
    /// <param name="address">The 48-bit address.</param>
    /// <returns>Six colon-separated hex bytes.</returns>
    private static string FormatAddress(ulong address) =>
        string.Join(':', Enumerable.Range(0, 6).Select(i => ((address >> (8 * (5 - i))) & 0xFF).ToString("X2")));
}
