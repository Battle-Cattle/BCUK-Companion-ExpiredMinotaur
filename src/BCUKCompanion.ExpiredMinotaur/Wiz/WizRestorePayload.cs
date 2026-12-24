namespace BCUKCompanion.ExpiredMinotaur.Wiz;

/// <summary>Turns a state read with <c>getPilot</c> back into the <c>setPilot</c> params that recreate it.</summary>
internal static class WizRestorePayload
{
    /// <summary>
    /// The params for a saved state. An off device is only switched off. An on one gets its brightness and the one
    /// mode it was in — a scene, a white temperature or colour channels — since sending more than one would let the
    /// device pick.
    /// </summary>
    /// <param name="status">The saved state.</param>
    /// <returns>The <c>setPilot</c> params; values the state doesn't have are left out.</returns>
    public static IReadOnlyDictionary<string, object> For(WizPilotStatus status)
    {
        var payload = new Dictionary<string, object> { ["state"] = status.State == true };
        if (status.State != true)
        {
            return payload;
        }

        Add(payload, "dimming", status.Dimming);
        if (status.SceneId > 0)
        {
            Add(payload, "sceneId", status.SceneId);
            Add(payload, "speed", status.Speed);
        }
        else if (status.Temp > 0)
        {
            Add(payload, "temp", status.Temp);
        }
        else
        {
            Add(payload, "r", status.R);
            Add(payload, "g", status.G);
            Add(payload, "b", status.B);
            Add(payload, "c", status.C);
            Add(payload, "w", status.W);
        }

        return payload;
    }

    /// <summary>Adds a value the state has.</summary>
    /// <param name="payload">The params being built.</param>
    /// <param name="name">The <c>setPilot</c> property.</param>
    /// <param name="value">Its value, or null when the device didn't report it.</param>
    private static void Add(Dictionary<string, object> payload, string name, int? value)
    {
        if (value is { } known)
        {
            payload[name] = known;
        }
    }
}
