using System.Windows;
using System.Windows.Controls;
using BCUKCompanion.ExpiredMinotaur.Treadmill.Ble;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;
using Orientation = System.Windows.Controls.Orientation;

namespace BCUKCompanion.ExpiredMinotaur.Treadmill.UI;

/// <summary>Lets the user pick which fitness machine to connect to. Nothing is preselected.</summary>
internal sealed class FitnessMachineDialog : Window
{
    private readonly ListBox list = new() { DisplayMemberPath = nameof(FitnessMachine.Label), MinHeight = 80 };

    /// <summary>Builds the dialog.</summary>
    /// <param name="machines">The machines to choose from.</param>
    public FitnessMachineDialog(IReadOnlyList<FitnessMachine> machines)
    {
        Title = "Choose your treadmill";
        Width = 360;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var connect = new Button { Content = "Connect", Width = 80, IsDefault = true, IsEnabled = false, Margin = new Thickness(0, 0, 8, 0) };
        connect.Click += (_, _) => DialogResult = true;
        list.SelectionChanged += (_, _) => connect.IsEnabled = list.SelectedItem is not null;
        list.ItemsSource = machines;

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0),
            Children = { connect, new Button { Content = "Cancel", Width = 80, IsCancel = true } },
        };
        Content = new StackPanel
        {
            Margin = new Thickness(12),
            Children =
            {
                new TextBlock { Text = "Only connect to a machine you know is yours.", Margin = new Thickness(0, 0, 0, 8) },
                list,
                buttons,
            },
        };
    }

    /// <summary>The chosen machine, or null if none is selected.</summary>
    public FitnessMachine? Result => list.SelectedItem as FitnessMachine;
}
