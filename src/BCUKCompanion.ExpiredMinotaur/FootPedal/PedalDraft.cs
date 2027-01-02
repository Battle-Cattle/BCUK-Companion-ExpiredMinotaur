using System.Globalization;
using BCUKCompanion.Core.Actions;

namespace BCUKCompanion.ExpiredMinotaur.FootPedal;

/// <summary>A pedal while it's being edited in the Actions window.</summary>
internal sealed class PedalDraft
{
    /// <summary>The shortest double tap or hold time the window accepts, in milliseconds.</summary>
    public const int MinTimeMs = 50;

    /// <summary>The longest double tap or hold time the window accepts, in milliseconds.</summary>
    public const int MaxTimeMs = 5000;

    /// <summary>Starts a pedal with nothing detected or assigned.</summary>
    /// <param name="name">What to call it.</param>
    public PedalDraft(string name) => Name = name;

    /// <summary>Starts editing a saved pedal. Its action lists are edited in place.</summary>
    /// <param name="pedal">The pedal, from a config loaded for the window.</param>
    public PedalDraft(Pedal pedal)
    {
        Name = pedal.Name;
        DeviceId = pedal.DeviceId;
        Key = pedal.Key;
        Tap = pedal.Tap;
        DoubleTap = pedal.DoubleTap;
        Hold = pedal.Hold;
    }

    /// <summary>What the user calls the pedal.</summary>
    public string Name { get; set; }

    /// <summary>The USB device; empty until the pedal is detected.</summary>
    public string DeviceId { get; set; } = string.Empty;

    /// <summary>The Windows virtual-key code the pedal sends.</summary>
    public int Key { get; set; }

    /// <summary>The actions a tap runs.</summary>
    public List<IEventAction> Tap { get; } = [];

    /// <summary>The actions a double tap runs.</summary>
    public List<IEventAction> DoubleTap { get; } = [];

    /// <summary>The actions holding the pedal runs.</summary>
    public List<IEventAction> Hold { get; } = [];

    /// <summary>The actions one way of pressing the pedal runs.</summary>
    /// <param name="gesture">How the pedal is pressed.</param>
    /// <returns>The list being edited.</returns>
    public List<IEventAction> ActionsFor(PedalGesture gesture) => gesture switch
    {
        PedalGesture.Tap => Tap,
        PedalGesture.DoubleTap => DoubleTap,
        _ => Hold,
    };

    /// <summary>The pedal as it's saved.</summary>
    /// <returns>A pedal holding the same action lists; a blank name becomes "Pedal".</returns>
    public Pedal ToPedal() => new()
    {
        Name = string.IsNullOrWhiteSpace(Name) ? "Pedal" : Name.Trim(),
        DeviceId = DeviceId,
        Key = Key,
        Tap = Tap,
        DoubleTap = DoubleTap,
        Hold = Hold,
    };

    /// <summary>Whether both pedals answer to the same model and key, so one press runs both.</summary>
    /// <param name="other">The other pedal.</param>
    /// <returns>False when either hasn't been detected.</returns>
    public bool SharesKeyWith(PedalDraft other) =>
        DeviceId.Length > 0 && Key == other.Key && string.Equals(DeviceId, other.DeviceId, StringComparison.OrdinalIgnoreCase);

    /// <summary>The first "Pedal N" no pedal is called.</summary>
    /// <param name="pedals">The pedals there are.</param>
    /// <returns>The name.</returns>
    public static string NextName(IReadOnlyCollection<PedalDraft> pedals)
    {
        var number = 1;
        while (pedals.Any(p => string.Equals(p.Name, $"Pedal {number}", StringComparison.OrdinalIgnoreCase)))
        {
            number++;
        }

        return $"Pedal {number}";
    }

    /// <summary>Reads a double tap or hold time typed by the user.</summary>
    /// <param name="text">The text.</param>
    /// <param name="milliseconds">The time, when the method returns true.</param>
    /// <returns>Whether it's a whole number from <see cref="MinTimeMs"/> to <see cref="MaxTimeMs"/>.</returns>
    public static bool TryParseTime(string text, out int milliseconds) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out milliseconds)
        && milliseconds is >= MinTimeMs and <= MaxTimeMs;

    /// <summary>The row shown in the pedals list.</summary>
    /// <returns>The name.</returns>
    public override string ToString() => Name;
}

/// <summary>A double tap or hold time while it's being typed. Text that isn't a usable time keeps the last one finished.</summary>
/// <param name="saved">The saved time, in milliseconds.</param>
internal sealed class PressTime(int saved)
{
    private int kept = saved;

    /// <summary>What's in the box.</summary>
    public string Text { get; set; } = saved.ToString(CultureInfo.CurrentCulture);

    /// <summary>Whether <see cref="Text"/> is a usable time.</summary>
    public bool Usable => PedalDraft.TryParseTime(Text, out _);

    /// <summary>The time to save, in milliseconds: the typed one, or the last one finished when it isn't usable.</summary>
    public int Value => PedalDraft.TryParseTime(Text, out var typed) ? typed : kept;

    /// <summary>Keeps the time once the user has finished typing it, e.g. on leaving the box.</summary>
    public void Finish() => kept = Value;
}
