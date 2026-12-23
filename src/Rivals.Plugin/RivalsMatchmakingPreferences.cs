using BepInEx.Configuration;

namespace Rivals.Plugin;

internal sealed class RivalsMatchmakingPreferences(ConfigFile config)
{
    private readonly ConfigEntry<bool> friendsOnly = config.Bind("Matchmaking", "FriendsOnly", false,
        "Use Steam friends for Join Queue. Private codes have their own crew limit.");
    private readonly ConfigEntry<bool> sharePresence = config.Bind("Matchmaking", "ShareOnlinePresence", true,
        "Count this Rivals session as online in the configured pool. Shares a temporary session ID and mod fingerprint. Turn off to keep viewing counts without contributing.");
    private readonly ConfigEntry<int> privateCrews = config.Bind("Matchmaking", "PrivateCrewCount", 2,
        new ConfigDescription("Total crews to wait for when hosting a private code, including your own.",
            new AcceptableValueRange<int>(2, 3)));

    internal bool FriendsOnly { get => friendsOnly.Value; set => friendsOnly.Value = value; }
    internal bool SharePresence { get => sharePresence.Value; set => sharePresence.Value = value; }
    internal int PrivateCrews { get => privateCrews.Value; set => privateCrews.Value = value; }
}
