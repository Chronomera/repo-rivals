using Rivals.Rules;

namespace Rivals.Plugin;

internal sealed class RivalPoolPopulation(Uri queueEndpoint, RivalsModLoadout loadout, Func<bool> sharePresence) : IDisposable
{
    private readonly Guid session = Guid.NewGuid();
    private readonly CancellationTokenSource cancel = new();
    private DateTimeOffset nextHeartbeat;
    private DateTimeOffset nextRead;
    private (string Region, Guid OwnOffer, bool Compare)? view;
    private (string Region, Guid OwnOffer, bool Compare)? requestView;
    private Task<RivalPoolPopulationCounts?>? pending;
    private RivalsLoadoutSnapshot? requestLoadout;
    private RivalPoolPopulationCounts? counts;
    private bool unavailable;

    internal Uri QueueEndpoint => queueEndpoint;
    internal int? Eligible => counts?.Eligible;
    internal string[] ExtraMods { get; private set; } = [];

    internal string Status
    {
        get
        {
            if (counts is not { } population)
                return unavailable ? "Rivals population unavailable." : "Checking Rivals population…";
            var queue = population.Eligible is { } queued
                ? $"Eligible queue ({view?.Region}): {queued}" : "Eligible queue: join an online lobby";
            return $"{queue}\nCompatible online: {population.Playing}";
        }
    }

    internal void Poll(DateTimeOffset now, (string Region, Guid OwnOffer, bool Compare)? nextView)
    {
        if (view != nextView)
        {
            view = nextView;
            nextRead = default;
            counts = null;
            unavailable = false;
            ExtraMods = [];
        }

        if (pending is { IsCompleted: true } completed)
        {
            pending = null;
            if (view.HasValue && requestView == view)
            {
                counts = completed.GetAwaiter().GetResult();
                unavailable = !counts.HasValue;
                ExtraMods = counts?.ExtraMods is { } extra ? requestLoadout?.ExtraLabels(extra) ?? [] : [];
            }
        }

        var sharing = sharePresence();
        var publish = sharing && now >= nextHeartbeat;
        if (pending is not null || !publish && (!view.HasValue || now < nextRead))
            return;

        var fingerprint = loadout.Read();
        if (!fingerprint.IsCompleted)
            return;
        if (fingerprint.GetAwaiter().GetResult() is not { } profile)
        {
            counts = null;
            unavailable = true;
            ExtraMods = [];
            nextRead = nextHeartbeat = now.AddSeconds(10);
            return;
        }

        if (publish)
            nextHeartbeat = now.AddSeconds(10);
        nextRead = now.AddSeconds(2);
        requestView = view;
        requestLoadout = profile;
        var request = new RivalPoolPopulationRequest(profile.Fingerprint, sharing ? session : Guid.Empty, publish,
            view?.Region ?? "", view?.OwnOffer ?? Guid.Empty, view is { Compare: true } ? profile.ComparisonLoadout : null);
        pending = RivalPoolHttp.Population(queueEndpoint, request, cancel.Token);
    }

    public void Dispose()
    {
        cancel.Cancel();
        cancel.Dispose();
    }
}
