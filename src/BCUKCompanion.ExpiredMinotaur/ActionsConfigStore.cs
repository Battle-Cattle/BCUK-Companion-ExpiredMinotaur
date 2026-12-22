using BCUKCompanion.Core.Actions;

namespace BCUKCompanion.ExpiredMinotaur;

/// <summary>
/// Loads and saves <c>actions-config.json</c>. Wiz devices with an unparseable IP address are kept
/// as they are, so saving never erases a hand-edited entry; their actions fail with a clear message.
/// </summary>
/// <param name="dataFolderName">Name of the per-app data folder under the user's profile that holds the config file.</param>
/// <param name="registry">Registry of the action types the stored actions are deserialized against.</param>
public sealed class ActionsConfigStore(string dataFolderName, EventActionTypeRegistry registry)
    : EventActionConfigStore<ActionsConfig>(dataFolderName, "actions-config.json", registry)
{
    // The change the current thread's Update is making, applied by OnLoaded under the store's lock.
    private readonly ThreadLocal<Func<ActionsConfig, bool>?> pendingChange = new();

    /// <summary>
    /// Loads the config, changes it and saves it as one step, so a save from another thread can't land
    /// in between and be overwritten.
    /// </summary>
    /// <param name="change">Edits the loaded config; returns false to leave the file as it is.</param>
    public void Update(Func<ActionsConfig, bool> change)
    {
        pendingChange.Value = change;
        try
        {
            Load();
        }
        finally
        {
            pendingChange.Value = null;
        }
    }

    /// <inheritdoc/>
    protected override ActionsConfig OnLoaded(ActionsConfig config)
    {
        // Load holds the store's lock while calling this, and Save may re-enter it.
        if (pendingChange.Value is { } change)
        {
            pendingChange.Value = null;
            if (change(config))
            {
                Save(config);
            }
        }

        return config;
    }
}
