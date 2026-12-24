using System.Diagnostics.CodeAnalysis;

namespace BCUKCompanion.ExpiredMinotaur.Wiz.Actions;

/// <summary>What saving and restoring a device's state share: the slot the state is kept in.</summary>
public abstract class WizStateSlotAction : WizDeviceActionBase
{
    /// <summary>The slot's name, never null.</summary>
    private string slot = string.Empty;

    /// <summary>
    /// The name the state is kept under, so overlapping events can each keep their own; empty for the device's
    /// default slot. Surrounding spaces are ignored.
    /// </summary>
    [AllowNull]
    public string Slot
    {
        get => slot;
        set => slot = value?.Trim() ?? string.Empty;
    }

    /// <inheritdoc/>
    protected override bool SupportsPlugs => true;

    /// <summary>The action's name in the mappings list, without the slot.</summary>
    protected abstract string Verb { get; }

    /// <inheritdoc/>
    protected override string DescribeAction() => Slot.Length == 0 ? Verb : $"{Verb} ({Slot})";

    /// <inheritdoc/>
    protected override IReadOnlyList<string> ValidateDeviceSpecific(WizDevice device) => [];
}
