namespace BCUKCompanion.ExpiredMinotaur.Wiz.Effects;

/// <summary>
/// What a light or plug should look like at one step of an effect. Anything left null isn't sent, so the
/// device keeps it as it is; when the frame is off, nothing but that is sent.
/// </summary>
/// <param name="On">Whether the device is on.</param>
/// <param name="Color">The colour's red, green and blue components; takes precedence over <paramref name="Temperature"/>.</param>
/// <param name="Temperature">White colour temperature, in kelvin.</param>
/// <param name="Dimming">Brightness, 1–100%.</param>
public sealed record WizFrame(bool On, (byte R, byte G, byte B)? Color = null, int? Temperature = null, int? Dimming = null)
{
    /// <summary>The <c>setPilot</c> <c>params</c> object that shows this frame.</summary>
    /// <returns>The parameters by their protocol names.</returns>
    internal IReadOnlyDictionary<string, object> ToParams()
    {
        var result = new Dictionary<string, object> { ["state"] = On };
        if (!On)
        {
            return result;
        }

        if (Color is var (r, g, b))
        {
            result["r"] = r;
            result["g"] = g;
            result["b"] = b;
        }
        else if (Temperature is { } temperature)
        {
            result["temp"] = temperature;
        }

        if (Dimming is { } dimming)
        {
            result["dimming"] = dimming;
        }

        return result;
    }
}
