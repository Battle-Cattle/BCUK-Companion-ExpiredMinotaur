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
        // A lone machine is only assumed to be the user's when nothing at all is remembered.
        var machine = found.FirstOrDefault(m => m.Address == remembered)
            ?? (remembered is null && !unreadable && found.Count == 1 ? found[0] : null);
        if (machine is not null)
        {
            return new(machine, false, null);
        }

        return found.Count > 0 && canAsk
            ? new(null, true, null)
            : new(null, false, Problem(found.Count, remembered, unreadable));
    }

    /// <summary>Why there's no machine to use and no one to ask.</summary>
    /// <param name="foundCount">How many machines the scan heard.</param>
    /// <param name="remembered">The address of the machine used last, or null.</param>
    /// <param name="unreadable">Whether a machine is remembered but its address couldn't be read.</param>
    /// <returns>The status line.</returns>
    private static string Problem(int foundCount, ulong? remembered, bool unreadable)
    {
        if (foundCount == 0)
        {
            return "No fitness machine found. Is it powered on and in range?";
        }

        if (unreadable)
        {
            return "Couldn't read which treadmill is yours. Click Connect Treadmill to choose it.";
        }

        return remembered is null
            ? "Several fitness machines found. Click Connect Treadmill to choose one."
            : "Your treadmill wasn't found. Click Connect Treadmill to use a different one.";
    }
}
