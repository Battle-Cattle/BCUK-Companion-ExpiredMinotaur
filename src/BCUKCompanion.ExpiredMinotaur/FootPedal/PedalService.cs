using System.ComponentModel;
using System.IO;
using BCUKCompanion.Core.Actions;

namespace BCUKCompanion.ExpiredMinotaur.FootPedal;

/// <summary>Starts the saved foot pedals once the app can run their actions.</summary>
/// <param name="createInput">Starts reading the keyboards; called on the UI thread, and only when there are pedals.</param>
/// <param name="timeProvider">Times the gestures.</param>
internal sealed class PedalService(Func<IPedalInput> createInput, TimeProvider timeProvider) : IDisposable
{
    private PedalListener? listener;
    private PedalDetection? detection;
    private (Func<ActionsConfig> Load, Func<string, IReadOnlyList<IEventAction>, Task> Run, Action<string, string> ShowBalloon)? app;

    /// <summary>Loads the pedals and listens for them. A problem is shown in a balloon rather than stopping the app.</summary>
    /// <param name="load">Loads the saved config.</param>
    /// <param name="run">Runs a gesture's actions.</param>
    /// <param name="showBalloon">Shows a tray balloon (title, text).</param>
    public void Start(
        Func<ActionsConfig> load, Func<string, IReadOnlyList<IEventAction>, Task> run, Action<string, string> showBalloon)
    {
        app = (load, run, showBalloon);
        Reload();
    }

    /// <summary>
    /// Replaces the running pedals with the saved ones, dropping presses in progress. The keyboards stay
    /// registered while there are pedals. Does nothing before <see cref="Start"/>, or while a pedal is being
    /// detected, which reloads when it ends. Call it on the UI thread.
    /// </summary>
    public void Reload()
    {
        if (detection is not null || app is not var (load, run, showBalloon))
        {
            return;
        }

        try
        {
            var config = load();
            if (config.Pedals is not { Count: > 0 })
            {
                Stop();
            }
            else if (listener is null)
            {
                listener = new PedalListener(createInput(), config, run, timeProvider);
            }
            else
            {
                listener.Update(config);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            // The old pedals may hold actions the save removed, so they stop too.
            Stop();
            showBalloon("Foot pedal not working", ex.Message);
        }
    }

    /// <summary>
    /// Waits for a key to learn a pedal from. The pedals stop running until the returned detection is disposed,
    /// because Windows gives a process one keyboard registration. Call it on the UI thread.
    /// </summary>
    /// <param name="detected">Called once with the key; see <see cref="PedalDetection"/>.</param>
    /// <returns>The detection, to dispose when done or cancelled.</returns>
    /// <exception cref="Win32Exception">Windows refused the registration; the pedals are listening again.</exception>
    public IDisposable Detect(Action<KeyChange> detected)
    {
        // Forgotten first, so ending it doesn't start the pedals in between.
        var previous = detection;
        detection = null;
        previous?.Dispose();
        Stop();
        try
        {
            PedalDetection? started = null;
            started = new PedalDetection(createInput(), detected, () =>
            {
                // A replaced detection leaves the pedals to the one that replaced it.
                if (detection == started)
                {
                    detection = null;
                    Reload();
                }
            });
            return detection = started;
        }
        catch (Win32Exception)
        {
            Reload();
            throw;
        }
    }

    /// <summary>Stops listening.</summary>
    public void Dispose()
    {
        // Forgotten first, so ending a detection doesn't start the pedals again.
        app = null;
        detection?.Dispose();
        Stop();
    }

    /// <summary>Drops the listener, if there is one.</summary>
    private void Stop()
    {
        listener?.Dispose();
        listener = null;
    }
}
