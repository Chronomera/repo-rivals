using System.Reflection;
using HarmonyLib;
using Photon.Realtime;
using Photon.Voice.PUN;
using Steamworks;
using Steamworks.Data;

namespace Rivals.Plugin;

internal sealed class PlatformBindings
{
    private readonly FieldInfo steamLobby = FindField(ProbeTargets.PlatformFields[0]);
    private readonly FieldInfo voiceInstance = FindField(ProbeTargets.PlatformFields[1]);
    private readonly MethodInfo expectedVoiceRoom = GameMethods.Resolve(ProbeTargets.VoiceRoomName);

    // Retain the originating Steam lobby across the PUN-only move. Compare presence and
    // ownership without logging or transmitting a Steam ID or a room name.
    public bool TryReadSteamOrigin(out SteamId lobbyId, out SteamId ownerId)
    {
        lobbyId = default;
        ownerId = default;
        if (!SteamClient.IsValid || !SteamLobbyManager.instance ||
            steamLobby.GetValue(SteamLobbyManager.instance) is not Lobby lobby || !lobby.Members.Any(member => member.Id == SteamClient.SteamId))
            return false;

        lobbyId = lobby.Id;
        ownerId = lobby.Owner.Id;
        return (ulong)lobbyId != 0 && (ulong)ownerId != 0;
    }

    public bool TryReadSteamRoster(out ulong owner, out HashSet<ulong> members)
    {
        owner = 0;
        members = new();
        if (!SteamClient.IsValid || !SteamLobbyManager.instance ||
            steamLobby.GetValue(SteamLobbyManager.instance) is not Lobby lobby || (ulong)lobby.Id == 0)
            return false;
        owner = lobby.Owner.Id;
        members = lobby.Members.Select(member => (ulong)member.Id).ToHashSet();
        return owner != 0 && members.Contains(owner) && members.Contains(SteamClient.SteamId);
    }

    public bool VerifyVoiceRoom()
    {
        if (voiceInstance.GetValue(null) is not PunVoiceClient voice || !voice ||
            voice.Client is not { State: ClientState.Joined, CurrentRoom: { } current })
            return false;

        return expectedVoiceRoom.Invoke(voice, null) is string expected && current.Name == expected;
    }

    private static FieldInfo FindField((string Type, string Name, string FieldType) spec)
    {
        var field = AccessTools.DeclaredField(GameMethods.ResolveType(spec.Type), spec.Name);
        return field?.FieldType.FullName == spec.FieldType ? field : throw new MissingFieldException(spec.Type, spec.Name);
    }
}
