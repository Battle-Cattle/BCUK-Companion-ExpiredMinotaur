using BCUKCompanion.Core.Actions;

namespace BCUKCompanion.ExpiredMinotaur;

/// <summary>
/// Loads and saves <c>actions-config.json</c>. Wiz devices with an unparseable IP address are kept
/// as they are, so saving never erases a hand-edited entry; their actions fail with a clear message.
/// </summary>
/// <param name="dataFolderName">Name of the per-app data folder under the user's profile that holds the config file.</param>
/// <param name="registry">Registry of the action types the stored actions are deserialized against.</param>
public sealed class ActionsConfigStore(string dataFolderName, EventActionTypeRegistry registry)
    : EventActionConfigStore<ActionsConfig>(dataFolderName, "actions-config.json", registry);
