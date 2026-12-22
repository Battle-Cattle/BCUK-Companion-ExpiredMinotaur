using System.Windows;
using System.Windows.Controls;
using BCUKCompanion.ExpiredMinotaur.Treadmill.Ble;
using System.Windows.Threading;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;

namespace BCUKCompanion.ExpiredMinotaur.Treadmill.UI;

/// <summary>
/// The treadmill connection panel at the top of the Actions window: Connect/Disconnect buttons,
/// the latest status message and a once-a-second speed line. Call <see cref="Detach"/> when the
/// window closes.
/// </summary>
public sealed class TreadmillPanel : StackPanel
{
    private readonly TreadmillClient treadmillClient;

    private readonly TextBlock statusText = new() { Margin = new Thickness(0, 0, 0, 4) };
    private readonly TextBlock speedText = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly Button connectButton = new() { Content = "Connect Treadmill", Width = 130, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button disconnectButton = new() { Content = "Disconnect Treadmill", Width = 130, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button forgetButton = new() { Content = "Forget Treadmill", Width = 130 };

    private readonly DispatcherTimer speedTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    // Tracks a Connect/Disconnect in flight so the 1-second speedTimer tick doesn't re-enable
    // the button mid-operation (TreadmillClient.IsConnected alone doesn't reflect "connecting"),
    // which would let a second click queue another request behind TreadmillClient's write lock.
    private bool operationInProgress;

    /// <summary>Builds the panel and starts following <paramref name="treadmillClient"/>.</summary>
    /// <param name="treadmillClient">The shared treadmill connection the panel controls.</param>
    public TreadmillPanel(TreadmillClient treadmillClient)
    {
        this.treadmillClient = treadmillClient;
        Margin = new Thickness(12, 12, 12, 0);

        // StatusChanged fires on whatever thread triggered it (a BLE callback thread, or the
        // follow timer's thread-pool thread) — marshal onto the UI thread ourselves.
        treadmillClient.StatusChanged += OnStatusChanged;

        connectButton.Click += async (_, _) => await RunConnectionOperationAsync(() => treadmillClient.ConnectAsync(ChooseAsync), "Connect").ConfigureAwait(true);
        forgetButton.Click += async (_, _) => await RunConnectionOperationAsync(treadmillClient.ForgetTreadmillAsync, "Forget").ConfigureAwait(true);
        disconnectButton.Click += async (_, _) => await RunConnectionOperationAsync(treadmillClient.DisconnectAsync, "Disconnect").ConfigureAwait(true);

        speedTimer.Tick += (_, _) => RefreshSpeedText();
        RefreshSpeedText();
        speedTimer.Start();

        Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 8),
            Children = { connectButton, disconnectButton, forgetButton },
        });
        Children.Add(statusText);
        Children.Add(speedText);
    }

    // A connect can outlive its window, which then can't own the chooser.
    private bool detached;

    /// <summary>Shows the machine chooser modally (true for OK); tests replace it.</summary>
    internal Func<Window, bool?> ShowDialogWindow { get; set; } = window => window.ShowDialog();

    /// <summary>Stops the speed timer and stops listening to the treadmill's status messages.</summary>
    public void Detach()
    {
        detached = true;
        speedTimer.Stop();
        treadmillClient.StatusChanged -= OnStatusChanged;
    }

    /// <summary>Shows a treadmill status message, marshalled onto the UI thread.</summary>
    /// <remarks>
    /// InvokeAsync, not Invoke: TreadmillClient raises StatusChanged while holding its write lock,
    /// and blocking that thread on the UI thread would deadlock if the UI thread ever waited on
    /// the same lock.
    /// </remarks>
    /// <param name="sender">The <see cref="TreadmillClient"/> that raised the event.</param>
    /// <param name="message">The status text to show.</param>
    private void OnStatusChanged(object? sender, string message) =>
        _ = Dispatcher.InvokeAsync(() => statusText.Text = message);

    /// <summary>Asks, on the UI thread, which of the machines found to use.</summary>
    /// <param name="machines">The machines the scan heard.</param>
    /// <returns>A task completing with the chosen one, or null if the dialog was cancelled or the panel's window has closed.</returns>
    private Task<FitnessMachine?> ChooseAsync(IReadOnlyList<FitnessMachine> machines) =>
        Dispatcher.InvokeAsync(() =>
        {
            // A Disconnect can cancel the connect while this is still waiting for the UI thread.
            if (detached || treadmillClient.IsConnectCancelled)
            {
                return null;
            }

            var dialog = new FitnessMachineDialog(machines) { Owner = Window.GetWindow(this) };
            return ShowDialogWindow(dialog) == true ? dialog.Result : null;
        }).Task;

    /// <summary>Updates the current/target speed line (every second) and the connection buttons.</summary>
    private void RefreshSpeedText()
    {
        speedText.Text = TreadmillPanelState.FormatSpeed(treadmillClient.CurrentSpeedKmh, treadmillClient.TargetSpeedKmh);
        RefreshConnectionButtons();
    }

    /// <summary>Enables Connect or Disconnect to match the connection; while connecting, only Disconnect, which cancels it.</summary>
    private void RefreshConnectionButtons()
    {
        (connectButton.IsEnabled, disconnectButton.IsEnabled) =
            TreadmillPanelState.ConnectionButtons(operationInProgress, treadmillClient.IsConnected, treadmillClient.IsConnecting);
        forgetButton.IsEnabled = !operationInProgress && treadmillClient.HasRememberedTreadmill;
    }

    /// <summary>Runs a connect, disconnect or forget, keeping the buttons disabled until it finishes.</summary>
    /// <param name="operation">Starts the connect or disconnect.</param>
    /// <param name="label">"Connect", "Disconnect" or "Forget", for the failure message.</param>
    /// <returns>A task that completes once the attempt has finished, successful or not.</returns>
    private async Task RunConnectionOperationAsync(Func<Task> operation, string label)
    {
        operationInProgress = true;
        RefreshConnectionButtons();
        try
        {
            var running = operation();

            // A connect has started by now, which lets Disconnect cancel it.
            RefreshConnectionButtons();
            await running.ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            statusText.Text = $"{label} failed: {ex.Message}";
        }
        finally
        {
            operationInProgress = false;
            RefreshConnectionButtons();
        }
    }
}
