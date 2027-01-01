using BCUKCompanion.Core.Actions;

namespace BCUKCompanion.ExpiredMinotaur.FootPedal;

/// <summary>A way of pressing a pedal.</summary>
public enum PedalGesture
{
    /// <summary>One short press.</summary>
    Tap,

    /// <summary>Two short presses close together.</summary>
    DoubleTap,

    /// <summary>A press kept down.</summary>
    Hold,
}

/// <summary>One foot pedal: the key it sends, and what each way of pressing it runs.</summary>
public sealed record Pedal
{
    /// <summary>What the user calls the pedal; failures are reported under it.</summary>
    public string Name { get; init => field = value ?? "Pedal"; } = "Pedal";

    /// <summary>The USB device, e.g. <c>VID_3553&amp;PID_B001&amp;MI_00</c>. It survives moving to another port.</summary>
    public string DeviceId { get; init => field = value ?? string.Empty; } = string.Empty;

    /// <summary>The Windows virtual-key code the pedal sends.</summary>
    public int Key { get; init; }

    /// <summary>The actions a tap runs, in order.</summary>
    public List<IEventAction> Tap { get; init => field = value ?? []; } = [];

    /// <summary>The actions a double tap runs, in order.</summary>
    public List<IEventAction> DoubleTap { get; init => field = value ?? []; } = [];

    /// <summary>The actions holding the pedal runs, in order.</summary>
    public List<IEventAction> Hold { get; init => field = value ?? []; } = [];

    /// <summary>The actions one way of pressing the pedal runs.</summary>
    /// <param name="gesture">How the pedal was pressed.</param>
    /// <returns>The actions; empty when nothing is assigned.</returns>
    public IReadOnlyList<IEventAction> ActionsFor(PedalGesture gesture) => gesture switch
    {
        PedalGesture.Tap => Tap,
        PedalGesture.DoubleTap => DoubleTap,
        _ => Hold,
    };
}
