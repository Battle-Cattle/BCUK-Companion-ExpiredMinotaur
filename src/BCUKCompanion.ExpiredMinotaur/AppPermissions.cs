using BCUKCompanion.Core;

namespace BCUKCompanion.ExpiredMinotaur;

/// <summary>
/// The permissions the app asks for at login. Kept outside <see cref="Program"/>, so it can be tested without
/// loading WPF.
/// </summary>
internal static class AppPermissions
{
    /// <summary>
    /// Receiving events, and running each of Core's bot actions. Someone logged in with fewer is asked to log
    /// in again.
    /// </summary>
    internal static IReadOnlyList<string> All { get; } =
    [
        ApiPermissions.CompanionEvents,
        ApiPermissions.SfxPlay,
        ApiPermissions.VoiceControl,
        ApiPermissions.CommandsTrigger,
        ApiPermissions.CommandsManage,
        ApiPermissions.RaffleStart,
        ApiPermissions.VideosPlay,
        ApiPermissions.ClipsCreate,
    ];
}
