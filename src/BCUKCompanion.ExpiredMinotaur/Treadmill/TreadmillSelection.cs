using BCUKCompanion.ExpiredMinotaur.Treadmill.Ble;

namespace BCUKCompanion.ExpiredMinotaur.Treadmill;

/// <summary>What a connect should do with what its scan found.</summary>
/// <param name="Machine">The machine to connect to, or null.</param>
/// <param name="Ask">True to let the user choose from what was found.</param>
/// <param name="Problem">The status line when there's nothing to connect to and nothing to ask.</param>
internal readonly record struct TreadmillChoice(FitnessMachine? Machine, bool Ask, string? Problem);

/// <summary>Decides which fitness machine to connect to, so a neighbour's or a second machine isn't picked up by chance.</summary>
internal static class TreadmillSelection
{
    /// <summary>
    /// The remembered machine whenever it was heard. Otherwise a lone machine is used only when none is
    /// remembered (and not merely unreadable); anything else needs the user, who isn't there for an automatic reconnect.
    /// </summary>
    /// <param name="found">The machines the scan heard.</param>
    /// <param name="remembered">The address of the machine used last, or null.</param>
    /// <param name="canAsk">Whether the user clicked Connect and can be asked to choose.</param>
    /// <param name="unreadable">Whether a machine is remembered but its address couldn't be read.</param>
    /// <returns>The machine, a request to ask, or the reason for neither.</returns>
    public static TreadmillChoice Select(IReadOnlyList<FitnessMachine> found, ulong? remembered, bool canAsk, bool unreadable = false)
    {
        if (found.FirstOrDefault(m => m.Address == remembered) is { } known)
        {
            return new(known, false, null);
        }

        if (found.Count == 0)
        {
            return new(null, false, "No fitness machine found. Is it powered on and in range?");
        }

        if (remembered is null && !unreadable && found.Count == 1)
        {
            return new(found[0], false, null);
        }

        if (canAsk)
        {
            return new(null, true, null);
        }

        if (unreadable)
        {
            return new(null, false, "Couldn't read which treadmill is yours. Click Connect Treadmill to choose it.");
        }

        return new(null, false, remembered is null
            ? "Several fitness machines found. Click Connect Treadmill to choose one."
            : "Your treadmill wasn't found. Click Connect Treadmill to use a different one.");
    }
}
