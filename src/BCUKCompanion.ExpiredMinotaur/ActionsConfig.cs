using BCUKCompanion.Core.Actions;
using BCUKCompanion.Core.Shortcuts;
using BCUKCompanion.ExpiredMinotaur.FootPedal;
using BCUKCompanion.ExpiredMinotaur.Wiz;
using BCUKCompanion.TrayApp.Actions;

namespace BCUKCompanion.ExpiredMinotaur;

/// <summary>
/// The single on-disk config for every integration: the Wiz device list plus one shared list of
/// <see cref="EventActionMapping"/>, so a mapping's actions can mix Wiz and Treadmill (and any
/// future integration's) kinds instead of each integration keeping its own separate mappings.
/// </summary>
public sealed record ActionsConfig : IEventActionMappingsConfig, IActionShortcutsConfig
{
    /// <summary>The WiZ lights and plugs the Wiz actions can target.</summary>
    public List<WizDevice> Devices { get; init; } = [];

    /// <summary>Which bot events run which actions.</summary>
    public List<EventActionMapping> Mappings { get; init; } = [];

    /// <summary>Keyboard shortcuts that run actions, edited on the Shortcuts tab.</summary>
    public List<ActionShortcut> Shortcuts { get; init => field = value ?? []; } = [];

    /// <summary>The foot pedals and what each way of pressing them runs.</summary>
    public List<Pedal> Pedals { get; init => field = value ?? []; } = [];

    /// <summary>How long after a pedal comes up a second press still makes a double tap, in milliseconds.</summary>
    public int PedalDoubleTapMs { get; init; } = 300;

    /// <summary>How long a pedal must stay down to count as held, in milliseconds.</summary>
    public int PedalHoldMs { get; init; } = 500;
}
