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
        app.MapPost(RivalPoolHttp.Route, async (HttpContext request) =>
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(request.RequestAborted);
            deadline.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                var body = await RivalPoolHttp.Read(request.Request.Body, deadline.Token);
                if (body is null || RivalPoolOffer.Decode(body) is not { } offer)
                    return Results.BadRequest();
                request.Response.Headers.CacheControl = "no-store";
                return Results.Text(pool.Observe(offer, DateTimeOffset.UtcNow).Encode());
            }
            catch (OperationCanceledException)
            {
                return Results.StatusCode(408);
            }
        });
        return app;
    }
}
