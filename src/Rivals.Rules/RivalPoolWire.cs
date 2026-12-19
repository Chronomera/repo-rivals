using System.Globalization;
using System.Net.Http;
using System.Text;

namespace Rivals.Rules;

public readonly record struct RivalPoolOffer(Guid Id, Guid Lease, ulong Steam, string Fingerprint, string Region,
    int QueueMilliseconds = 0, bool Listening = false, bool Cancel = false)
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

public static class RivalPoolHttp
{
    public const string Route = "/rivals/v1/queue";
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

    public static async Task<RivalPoolReply?> Send(Uri endpoint, RivalPoolOffer offer, CancellationToken cancel)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(offer.Encode(), Encoding.UTF8, "text/plain")
            };
            using var reply = await Client.Value.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            if (!reply.IsSuccessStatusCode || reply.Content.Headers.ContentLength > Limit)
                return null;
            using var stream = await reply.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var value = await Read(stream, deadline.Token).ConfigureAwait(false);
            return value is null ? null : RivalPoolReply.Decode(value);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            return null;
        }
    }

    public static async Task<string?> Read(Stream stream, CancellationToken cancel)
    {
        var buffer = new byte[Limit + 1];
        var count = 0;
        while (count <= Limit)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(count), cancel).ConfigureAwait(false);
            if (read == 0)
                return Encoding.UTF8.GetString(buffer, 0, count);
            count += read;
        }
        return null;
    }
}
