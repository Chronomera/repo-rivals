using System.Net;
using Rivals.Rules;

namespace Rivals.DiscoveryHost;

public static class Program
{
    public static Task Main() => Create(38751).RunAsync();

    public static WebApplication Create(int port)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseSetting(WebHostDefaults.PreferHostingUrlsKey, "false");
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.Configure(new ConfigurationBuilder().Build());
            server.Listen(IPAddress.Loopback, port);
            server.Limits.MaxRequestBodySize = 320;
            server.Limits.MaxConcurrentConnections = 128;
            server.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
        });
        var pool = new RivalPool();
        var app = builder.Build();
        var timer = new Timer(_ => pool.Expire(DateTimeOffset.UtcNow), null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
        app.Lifetime.ApplicationStopped.Register(timer.Dispose);
        Func<HttpContext, Task<IResult>> queue = request => Reply(request, body =>
            RivalPoolOffer.Decode(body) is { } offer
                ? pool.Observe(offer with { Loadout = ReadLoadout(request) }, DateTimeOffset.UtcNow).Encode() : null);
        Func<HttpContext, Task<IResult>> population = request => Reply(request, body =>
            RivalPoolPopulationRequest.Decode(body) is { } probe
                ? pool.Population(probe with { Loadout = ReadLoadout(request) }, DateTimeOffset.UtcNow).Encode() : null);
        app.MapPost(RivalPoolHttp.Route, queue);
        app.MapPost(RivalPoolHttp.PopulationRoute, population);
        return app;
    }

    private static string? ReadLoadout(HttpContext request) =>
        request.Request.Headers.TryGetValue(RivalPoolLoadouts.Header, out var value) && value.Count == 1 &&
        RivalPoolLoadouts.Read(value[0]) is not null ? value[0] : null;

    private static async Task<IResult> Reply(HttpContext request, Func<string, string?> respond)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(request.RequestAborted);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var body = await RivalPoolHttp.Read(request.Request.Body, deadline.Token);
            if (body is null || respond(body) is not { } reply)
                return Results.BadRequest();
            request.Response.Headers.CacheControl = "no-store";
            return Results.Text(reply);
        }
        catch (OperationCanceledException)
        {
            return Results.StatusCode(408);
        }
    }
}
