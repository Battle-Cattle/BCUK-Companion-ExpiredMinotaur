namespace BCUKCompanion.ExpiredMinotaur.Wiz;

/// <summary>Words the result of a discovery scan so a scan that found nothing can be told apart from one whose finds were already added.</summary>
public static class WizDiscoveryStatus
{
    /// <summary>Describes a finished scan.</summary>
    /// <param name="networksScanned">How many networks (broadcast addresses) the request was sent to.</param>
    /// <param name="answered">How many devices answered, including ones already added.</param>
    /// <param name="newDevices">How many of those are not already in the device list.</param>
    /// <returns>A one-line summary for the dialog's status text.</returns>
    public static string Describe(int networksScanned, int answered, int newDevices)
    {
        var networks = networksScanned == 1 ? "1 network" : $"{networksScanned} networks";
        if (answered == 0)
        {
            return $"Scanned {networks}, but no devices answered. Check the lights are on and on the same network, or add one by IP address.";
        }

        var alreadyAdded = answered - newDevices;
        if (newDevices == 0)
        {
            return $"No new devices found. Scanned {networks}: {answered} answered, all already added.";
        }

        return $"Found {newDevices} new device(s). Scanned {networks}: {answered} answered, {alreadyAdded} already added.";
    }
}
