using Rivals.Rules;

namespace Rivals.Plugin;

internal static class InternetJoinFeedback
{
    internal const string Expired = "This Rivals lobby expired. Use a fresh code to try again.";

    internal static (InternetLobbyCode? Code, string Message) Submit(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return (null, "Paste your friend's lobby code first.");
        if (InternetLobbyCode.Parse(input) is not { } code)
            return (null, "Invalid lobby code format. Paste the full code your friend copied.");
        return (code, "Connecting to your friend's Rivals lobby…");
    }

    internal static string HostUnavailable(bool receivedReply) => receivedReply
        ? "Lost contact with the Rivals host. Ask them for a fresh code."
        : "No response from the Rivals host. Check that your friend is still hosting.";
}
