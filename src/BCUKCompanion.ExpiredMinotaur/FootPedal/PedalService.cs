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
    /// Replaces the running pedals with the saved ones, dropping presses in progress. Does nothing before
    /// <see cref="Start"/>. Call it on the UI thread.
    /// </summary>
    public void Reload()
    {
        if (app is not var (load, run, showBalloon))
        {
            return;
        }

        listener?.Dispose();
        listener = null;
        try
        {
            var config = load();
            if (config.Pedals is { Count: > 0 })
            {
                listener = new PedalListener(createInput(), config, run, timeProvider);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            showBalloon("Foot pedal not working", ex.Message);
        }
    }

    /// <summary>Stops listening.</summary>
    public void Dispose() => listener?.Dispose();
}
