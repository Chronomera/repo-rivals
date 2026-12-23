using System.Globalization;
using System.Net.Http;
using System.Text;

namespace Rivals.Rules;

public readonly record struct RivalPoolOffer(Guid Id, Guid Lease, ulong Steam, string Fingerprint, string Region,
    int QueueMilliseconds = 0, bool Listening = false, bool Cancel = false, string? Loadout = null)
{
    public bool Valid => Lease != Guid.Empty && Lease != Id && Steam != 0 &&
        new DiscoveryOffer(Id, Fingerprint, Region, Fingerprint, 1).Valid &&
        QueueMilliseconds is >= 0 and <= 600_000 && (!Listening || QueueMilliseconds > 0);

    public string Encode() => FormattableString.Invariant(
        $"1|{Id:N}|{Lease:N}|{Steam}|{Fingerprint}|{Region}|{QueueMilliseconds}|{(Listening ? 1 : 0)}|{(Cancel ? 1 : 0)}");

    public static RivalPoolOffer? Decode(string value)
    {
        if (value.Split('|') is not ["1", var id, var lease, var steam, var build, var region, var queue, "0" or "1", "0" or "1"] parts ||
            !Guid.TryParseExact(id, "N", out var ticket) || !Guid.TryParseExact(lease, "N", out var key) ||
            !ulong.TryParse(steam, NumberStyles.None, CultureInfo.InvariantCulture, out var account) ||
            !int.TryParse(queue, NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds))
            return null;
        var offer = new RivalPoolOffer(ticket, key, account, build, region, milliseconds, parts[7] == "1", parts[8] == "1");
        return offer.Valid ? offer : null;
    }
}

public enum RivalPoolStatus { Waiting, Compatible, Reserved, Ended, Rejected }

public readonly record struct RivalPoolReply(RivalPoolStatus Status, ulong Peer = 0, Guid PeerOffer = default,
    bool Hosting = false, bool HostListening = false)
{
    public string Encode() => FormattableString.Invariant(
        $"1|{(int)Status}|{Peer}|{PeerOffer:N}|{(Hosting ? 1 : 0)}|{(HostListening ? 1 : 0)}");

    public static RivalPoolReply? Decode(string value)
    {
        if (value.Split('|') is not ["1", var status, var peer, var offer, "0" or "1", "0" or "1"] parts ||
            !int.TryParse(status, NumberStyles.None, CultureInfo.InvariantCulture, out var kind) ||
            kind < (int)RivalPoolStatus.Waiting || kind > (int)RivalPoolStatus.Rejected ||
            !ulong.TryParse(peer, NumberStyles.None, CultureInfo.InvariantCulture, out var account) ||
            !Guid.TryParseExact(offer, "N", out var id))
            return null;
        var reply = new RivalPoolReply((RivalPoolStatus)kind, account, id, parts[4] == "1", parts[5] == "1");
        return (reply.Status == RivalPoolStatus.Reserved ? account != 0 && id != Guid.Empty
            : account == 0 && id == Guid.Empty && !reply.Hosting && !reply.HostListening) ? reply : null;
    }
}

public readonly record struct RivalPoolPopulationRequest(string Fingerprint, Guid Session, bool Publish,
    string Region = "", Guid OwnOffer = default, string? Loadout = null)
{
    public bool Valid => new RunSaveStamp(Fingerprint, Fingerprint).Valid && (!Publish || Session != Guid.Empty) &&
        Region is { Length: <= 30 } && Region.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-') &&
        (Region.Length > 0 || OwnOffer == Guid.Empty);

    public string Encode() => $"1|{Fingerprint}|{Session:N}|{(Publish ? 1 : 0)}|{Region}|{OwnOffer:N}";

    public static RivalPoolPopulationRequest? Decode(string value)
    {
        if (value.Split('|') is not ["1", var fingerprint, var session, "0" or "1", var region, var ownOffer] parts ||
            !Guid.TryParseExact(session, "N", out var id) || !Guid.TryParseExact(ownOffer, "N", out var offer))
            return null;
        var request = new RivalPoolPopulationRequest(fingerprint, id, parts[3] == "1", region, offer);
        return request.Valid ? request : null;
    }
}

public readonly record struct RivalPoolPopulationCounts(int? Eligible, int Playing, string? ExtraMods = null)
{
    public string Encode() => FormattableString.Invariant($"1|{Eligible ?? -1}|{Playing}") +
        (ExtraMods is null ? "" : "|" + ExtraMods);

    public static RivalPoolPopulationCounts? Decode(string value)
    {
        var parts = value.Split('|');
        if (parts is not (["1", _, _] or ["1", _, _, _]) ||
            !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var online) ||
            (parts.Length == 4 && RivalPoolLoadouts.Read(parts[3]) is null))
            return null;
        if (parts[1] == "-1")
            return new(null, online);
        return int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var queued)
            ? new(queued, online, queued == 0 && parts.Length == 4 ? parts[3] : null) : null;
    }
}

public static class RivalPoolHttp
{
    public const string Route = "/rivals/v1/queue";
    public const string PopulationRoute = "/rivals/v1/population";
    private const int Limit = 320;
    private static readonly Lazy<HttpClient> Client = new(() =>
        new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }));

    public static Uri? ResolveEndpoint(string configured, string defaultOrigin) =>
        string.Equals(configured.Trim(), "off", StringComparison.OrdinalIgnoreCase) ? null
            : Endpoint(string.IsNullOrWhiteSpace(configured) ? defaultOrigin : configured);

    public static Uri? Endpoint(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Host.Length == 0 ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath != "/" ||
            (uri.Scheme != Uri.UriSchemeHttps && (uri.Scheme != Uri.UriSchemeHttp || uri.Host != "127.0.0.1")))
            return null;
        return new Uri(uri, Route);
    }

    public static Task<RivalPoolReply?> Send(Uri endpoint, RivalPoolOffer offer, CancellationToken cancel) =>
        Send(endpoint, offer.Encode(), offer.Loadout, RivalPoolReply.Decode, cancel);

    public static Task<RivalPoolPopulationCounts?> Population(Uri queueEndpoint, RivalPoolPopulationRequest request, CancellationToken cancel) =>
        Send(new Uri(queueEndpoint, PopulationRoute), request.Encode(), request.Loadout, RivalPoolPopulationCounts.Decode, cancel);

    private static async Task<T?> Send<T>(Uri endpoint, string body, string? loadout, Func<string, T?> decode, CancellationToken cancel) where T : struct
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(body, Encoding.UTF8, "text/plain")
            };
            if (loadout is { Length: <= RivalPoolLoadouts.MaximumLength })
                request.Headers.TryAddWithoutValidation(RivalPoolLoadouts.Header, loadout);
            using var reply = await Client.Value.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            var limit = loadout is null ? Limit : Limit + RivalPoolLoadouts.MaximumLength;
            if (!reply.IsSuccessStatusCode || reply.Content.Headers.ContentLength > limit)
                return null;
            using var stream = await reply.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var value = await Read(stream, deadline.Token, limit).ConfigureAwait(false);
            return value is null ? null : decode(value);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            return null;
        }
    }

    public static async Task<string?> Read(Stream stream, CancellationToken cancel, int limit = Limit)
    {
        var buffer = new byte[limit + 1];
        var count = 0;
        while (count <= limit)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(count), cancel).ConfigureAwait(false);
            if (read == 0)
                return Encoding.UTF8.GetString(buffer, 0, count);
            count += read;
        }
        return null;
    }
}
