using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BCUKCompanion.TrayApp.Actions;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListBox = System.Windows.Controls.ListBox;
using Orientation = System.Windows.Controls.Orientation;
using TabControl = System.Windows.Controls.TabControl;
using TextBox = System.Windows.Controls.TextBox;

namespace BCUKCompanion.ExpiredMinotaur.FootPedal.UI;

/// <summary>What the Pedals tab needs from the window that hosts it.</summary>
/// <param name="BuildList">Builds the actions list for a gesture, over the pedal the second argument returns.</param>
/// <param name="Detect">Starts waiting for a pedal press, as <see cref="PedalService.Detect"/>; null when it can't.</param>
/// <param name="ShowStatus">Shows a message in the window's status line.</param>
internal sealed record PedalsTabHost(
    Func<PedalGesture, Func<PedalDraft?>, ActionListView> BuildList,
    Func<Action<KeyChange>, IDisposable>? Detect,
    Action<string> ShowStatus);

/// <summary>
/// The Actions window's "Pedals" tab: the pedals, and the selected one's name, detected key and actions for
/// tap, double tap and hold, with the press times below.
/// </summary>
internal sealed class PedalsTab : DockPanel
{
    private const string DetectText = "Detect pedal";

    private readonly ObservableCollection<PedalDraft> pedals;
    private readonly PedalsTabHost host;
    private readonly List<ActionListView> actionLists = [];
    private readonly ListBox pedalsList = new() { MinHeight = 120 };
    private readonly TextBox name = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock key = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Button detect = new() { Content = DetectText, Width = 110, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBlock timeProblem = new()
    {
        Foreground = System.Windows.Media.Brushes.Red,
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed,
    };

    private readonly DockPanel details = new() { Margin = new Thickness(8, 0, 0, 0) };

    // The detection waiting for a press; null when none is.
    private IDisposable? detection;

    private readonly PressTime doubleTap;
    private readonly PressTime hold;

    // Counts detections, so a press reported for a cancelled one is ignored.
    private int detectionNumber;

    /// <summary>Builds the tab over <paramref name="pedals"/>, which it edits in place.</summary>
    /// <param name="pedals">The window's pedals.</param>
    /// <param name="times">The saved double tap and hold times, in milliseconds.</param>
    /// <param name="host">The window's actions lists, detection and status line.</param>
    public PedalsTab(ObservableCollection<PedalDraft> pedals, (int DoubleTapMs, int HoldMs) times, PedalsTabHost host)
    {
        this.pedals = pedals;
        this.host = host;
        doubleTap = new PressTime(times.DoubleTapMs);
        hold = new PressTime(times.HoldMs);
        Margin = new Thickness(0, 12, 0, 12);

        pedalsList.ItemsSource = pedals;
        var timesPanel = BuildTimes();
        ShowTimeProblem();
        var listPanel = BuildPedalList();
        BuildDetails();
        SetDock(timesPanel, Dock.Bottom);
        SetDock(listPanel, Dock.Left);
        Children.Add(timesPanel);
        Children.Add(listPanel);
        Children.Add(details);

        pedalsList.SelectionChanged += (_, _) => ShowSelected();
        PreviewKeyDown += SwallowWhileDetecting;
        PreviewKeyUp += SwallowWhileDetecting;
        pedalsList.SelectedItem = pedals.FirstOrDefault();
        ShowSelected();
    }

    /// <summary>How long after a pedal comes up a second press still makes a double tap, in milliseconds.</summary>
    public int DoubleTapMs => doubleTap.Value;

    /// <summary>How long a pedal must stay down to count as held, in milliseconds.</summary>
    public int HoldMs => hold.Value;

    /// <summary>The selected pedal, or null.</summary>
    private PedalDraft? Selected => pedalsList.SelectedItem as PedalDraft;

    /// <summary>Redraws the actions lists, e.g. after a device was renamed.</summary>
    public void RefreshActions() => actionLists.ForEach(list => list.Refresh());

    /// <summary>Stops waiting for a pedal press, if waiting, so the pedals run again.</summary>
    public void CancelDetection()
    {
        if (detection is not { } current)
        {
            return;
        }

        detection = null;
        detectionNumber++;
        detect.Content = DetectText;
        current.Dispose();
        ShowKey();
    }

    /// <summary>The pedals list with its Add and Remove buttons.</summary>
    /// <returns>The left-hand column.</returns>
    private DockPanel BuildPedalList()
    {
        var add = new Button { Content = "Add Pedal", Width = 90, Margin = new Thickness(0, 0, 8, 0) };
        add.Click += (_, _) => OnAdd();
        var remove = new Button { Content = "Remove Pedal", Width = 100 };
        remove.Click += (_, _) => OnRemove();
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 8),
            Children = { add, remove },
        };

        var panel = new DockPanel { Width = 200 };
        SetDock(buttons, Dock.Top);
        panel.Children.Add(buttons);
        panel.Children.Add(pedalsList);
        return panel;
    }

    /// <summary>Fills the selected pedal's column: its name, key and an actions list per gesture.</summary>
    private void BuildDetails()
    {
        name.TextChanged += (_, _) => OnNameChanged();
        detect.Click += (_, _) => ToggleDetection();
        // Clicking elsewhere, another tab or another window ends the detection.
        detect.LostKeyboardFocus += (_, _) => CancelDetection();

        var keyRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        keyRow.Children.Add(detect);
        keyRow.Children.Add(key);

        var gestures = new TabControl();
        foreach (var (gesture, header) in new[]
            { (PedalGesture.Tap, "Tap"), (PedalGesture.DoubleTap, "Double tap"), (PedalGesture.Hold, "Hold") })
        {
            var list = host.BuildList(gesture, () => Selected);
            actionLists.Add(list);
            gestures.Items.Add(new TabItem { Header = header, Content = list.View });
        }

        foreach (var control in new UIElement[] { new TextBlock { Text = "Name" }, name, keyRow })
        {
            SetDock(control, Dock.Top);
            details.Children.Add(control);
        }

        details.Children.Add(gestures);
    }

    /// <summary>The double tap and hold time boxes, which apply to every pedal.</summary>
    /// <returns>The bottom row.</returns>
    private StackPanel BuildTimes()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        row.Children.Add(new TextBlock { Text = "Double tap time (ms)", VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(TimeBox(doubleTap));
        row.Children.Add(new TextBlock { Text = "Hold time (ms)", VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(TimeBox(hold));
        return new StackPanel { Children = { row, timeProblem } };
    }

    /// <summary>A box for one press time.</summary>
    /// <param name="time">The time it edits.</param>
    /// <returns>The box.</returns>
    private TextBox TimeBox(PressTime time)
    {
        var box = new TextBox { Width = 60, Margin = new Thickness(8, 0, 16, 0), Text = time.Text };
        box.TextChanged += (_, _) =>
        {
            time.Text = box.Text;
            ShowTimeProblem();
        };
        box.LostKeyboardFocus += (_, _) => time.Finish();
        return box;
    }

    /// <summary>Warns while either box holds something that can't be used.</summary>
    private void ShowTimeProblem()
    {
        timeProblem.Text = $"Enter a time from {PedalDraft.MinTimeMs} to {PedalDraft.MaxTimeMs} ms. The previous time is kept.";
        timeProblem.Visibility = doubleTap.Usable && hold.Usable ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Shows the selected pedal; its column is disabled when none is.</summary>
    private void ShowSelected()
    {
        CancelDetection();
        details.IsEnabled = Selected is not null;
        var text = Selected?.Name ?? string.Empty;
        // Only when different: setting it would move the cursor while typing.
        if (name.Text != text)
        {
            name.Text = text;
        }

        ShowKey();
        RefreshActions();
    }

    /// <summary>Shows the selected pedal's device and key.</summary>
    private void ShowKey() => key.Text = Selected switch
    {
        null => string.Empty,
        { DeviceId.Length: 0 } => "No pedal detected yet",
        var pedal => $"Key {(System.Windows.Forms.Keys)pedal.Key} on {pedal.DeviceId}",
    };

    /// <summary>Renames the selected pedal and redraws its row.</summary>
    private void OnNameChanged()
    {
        if (Selected is { } pedal && pedal.Name != name.Text)
        {
            pedal.Name = name.Text;
            pedalsList.Items.Refresh();
        }
    }

    /// <summary>Adds a pedal and selects it.</summary>
    private void OnAdd()
    {
        var pedal = new PedalDraft(PedalDraft.NextName(pedals));
        pedals.Add(pedal);
        pedalsList.SelectedItem = pedal;
    }

    /// <summary>Removes the selected pedal, with its actions.</summary>
    private void OnRemove()
    {
        if (Selected is not { } pedal)
        {
            host.ShowStatus("Select a pedal to remove.");
            return;
        }

        pedals.Remove(pedal);
    }

    /// <summary>Starts waiting for the selected pedal to be pressed, or cancels the wait.</summary>
    private void ToggleDetection()
    {
        if (detection is not null)
        {
            CancelDetection();
            return;
        }

        if (Selected is not { } pedal)
        {
            return;
        }

        if (host.Detect is not { } start)
        {
            host.ShowStatus("Pedals can't be detected here.");
            return;
        }

        var number = ++detectionNumber;
        try
        {
            // Deferred: the press is reported from inside the input, which ending the detection disposes.
            detection = start(change => Dispatcher.BeginInvoke(() => OnDetected(number, pedal, change)));
        }
        catch (Win32Exception ex)
        {
            host.ShowStatus($"Couldn't detect the pedal: {ex.Message}");
            return;
        }

        detect.Content = "Cancel";
        detect.Focus();
        key.Text = "Press and release the pedal";
    }

    /// <summary>Gives the pedal the key that was pressed.</summary>
    /// <param name="number">Which detection reported it.</param>
    /// <param name="pedal">The pedal being detected.</param>
    /// <param name="change">The key's release.</param>
    private void OnDetected(int number, PedalDraft pedal, KeyChange change)
    {
        if (number != detectionNumber)
        {
            return;
        }

        pedal.DeviceId = change.DeviceId;
        pedal.Key = change.Key;
        CancelDetection();
        var twin = pedals.FirstOrDefault(other => other != pedal && pedal.SharesKeyWith(other));
        host.ShowStatus(twin is null
            ? "Pedal detected. Save to use it."
            : $"Pedal detected, but {twin.Name} has the same key, so a press would run both.");
    }

    /// <summary>Keeps the pedal's key from pressing a button or typing while it's being detected.</summary>
    /// <param name="sender">The tab.</param>
    /// <param name="e">The key press or release.</param>
    private void SwallowWhileDetecting(object sender, KeyEventArgs e)
    {
        if (detection is not null)
        {
            e.Handled = true;
        }
    }
}
