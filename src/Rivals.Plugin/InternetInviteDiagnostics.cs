using Rivals.Rules;

namespace Rivals.Plugin;

internal sealed partial class InternetFixtureLaunch
{
    private sealed class InvitePeer(InviteCompatibility compatibility)
    {
        public InviteCompatibility Compatibility { get; set; } = compatibility;
        public (Guid Local, Guid Remote) Sent { get; set; }
        public string[]? Differences { get; set; }
    }

    private readonly Dictionary<ulong, InvitePeer> invitePeers = new();
    private RivalsLoadoutSnapshot? inviteLoadout;
    private Guid inviteConsent;
    private DateTimeOffset nextInviteCheck;
    private bool inventoryTooLarge;

    internal bool CanCompareInvite => HasCode && !Searching && invitation is null;
    internal bool SharingInviteMods => inviteConsent != Guid.Empty;

    internal string? InviteMismatch
    {
        get
        {
            if (code is not { } key || !CanCompareInvite)
                return null;
            var own = LocalInviteCheck(key);
            return invitePeers.Values.Select(peer => own.Difference(peer.Compatibility)).FirstOrDefault(text => text is not null);
        }
    }

    internal string[] InviteDifferences()
    {
        if (!SharingInviteMods)
            return [];
        var shared = invitePeers.Values.Where(peer => peer.Differences is not null).ToArray();
        var differences = new List<string>();
        for (var i = 0; i < shared.Length; i++)
        {
            if (shared.Length > 1)
                differences.Add($"Player {i + 1}");
            differences.AddRange(shared[i].Differences!);
        }
        return differences.ToArray();
    }

    internal string InviteComparisonStatus => inventoryTooLarge ? "Your inventory could not be sent within the invite limit." :
        !SharingInviteMods ? "Share your plugin IDs, versions and file fingerprints with other players who agree on this code." :
        invitePeers.Count == 0 ? "Waiting for a player to connect using this code." : "Waiting for the other player to share.";

    internal void ToggleInviteMods()
    {
        if (!CanCompareInvite)
            return;
        inviteConsent = SharingInviteMods ? Guid.Empty : Guid.NewGuid();
        foreach (var peer in invitePeers.Values)
            peer.Differences = null;
        inventoryTooLarge = false;
        nextInviteCheck = default;
    }

    private InviteCompatibility LocalInviteCheck(InternetLobbyCode key)
    {
        var check = new InviteCompatibility(key.Secret, RivalsPlugin.SupportedGame, compatibility, origin?.Region ?? "", inviteConsent);
        return check.Valid ? check : check with { Region = "" };
    }

    private bool InviteReportIncompatible(ulong sender, InternetLobbyReport report) =>
        report.Compatibility != compatibility || invitePeers.TryGetValue(sender, out var peer) &&
        (peer.Compatibility.GameBuild != RivalsPlugin.SupportedGame || peer.Compatibility.Fingerprint != report.Compatibility);

    private bool ReadInviteDiagnostics(SteamLobbyTransport transport, InternetLobbyCode key,
        (ulong Sender, byte[] Packet) frame, DateTimeOffset now)
    {
        if (InternetLobbyWire.DecodeInviteCompatibility(frame.Packet) is { } check)
        {
            if (check.Secret != key.Secret || coordinator is null && frame.Sender != key.Host)
            {
                if (coordinator is not null)
                    transport.Drop(frame.Sender);
                return true;
            }
            if (coordinator is not null)
                transport.Authenticate(frame.Sender);
            else
                lastState = now;
            if (!invitePeers.TryGetValue(frame.Sender, out var peer))
                invitePeers[frame.Sender] = new InvitePeer(check);
            else
            {
                if (peer.Compatibility.Consent != check.Consent || peer.Compatibility.Fingerprint != check.Fingerprint)
                    peer.Differences = null;
                peer.Compatibility = check;
            }
            return true;
        }
        if (InternetLobbyWire.DecodeInviteMods(frame.Packet) is not { } list)
            return false;
        if (SharingInviteMods && inviteLoadout is { } own && invitePeers.TryGetValue(frame.Sender, out var sender) &&
            list.Agreed(LocalInviteCheck(key), sender.Compatibility))
        {
            var differences = InviteModList.Differences(own.Plugins, list.Plugins);
            sender.Differences = differences.Length > 0 ? differences : [
                own.Fingerprint == sender.Compatibility.Fingerprint ? "The full mod fingerprints match."
                    : "Loaded plugins match. Check other installed DLLs and asset bundles."
            ];
        }
        return true;
    }

    private void SendInviteDiagnostics(SteamLobbyTransport transport, InternetLobbyCode key, DateTimeOffset now)
    {
        if (!CanCompareInvite || now < nextInviteCheck)
            return;
        nextInviteCheck = now.AddSeconds(1);
        var check = LocalInviteCheck(key);
        var packet = InternetLobbyWire.Encode(check);
        if (coordinator is null)
            transport.SendToHost(packet);
        foreach (var (steam, peer) in invitePeers)
        {
            if (coordinator is not null)
                transport.SendToPeer(steam, packet);
            var agreement = (check.Consent, peer.Compatibility.Consent);
            if (agreement.Item1 == Guid.Empty || agreement.Item2 == Guid.Empty || peer.Sent == agreement ||
                inventoryTooLarge || inviteLoadout is not { } profile)
                continue;
            var list = new InviteModList(key.Secret, agreement.Item1, agreement.Item2, profile.Plugins);
            if (!list.Valid)
            {
                inventoryTooLarge = true;
                return;
            }
            try
            {
                var payload = InternetLobbyWire.Encode(list);
                var sent = coordinator is null ? transport.SendToHost(payload) : transport.SendToPeer(steam, payload);
                if (sent)
                    peer.Sent = agreement;
            }
            catch (InvalidDataException)
            {
                inventoryTooLarge = true;
            }
        }
    }

    private void ClearInviteDiagnostics()
    {
        invitePeers.Clear();
        inviteConsent = Guid.Empty;
        nextInviteCheck = default;
        inventoryTooLarge = false;
    }
}
