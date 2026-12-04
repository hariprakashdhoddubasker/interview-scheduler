using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace InterviewScheduler.Tests;

/// <summary>
/// Stands in for notify.internal on a real loopback port, so the app's real HTTP client (resilience pipeline,
/// trace propagation and all) is what calls it.
/// </summary>
public sealed class FakeNotifyServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    private FakeNotifyServer(WebApplication app) => _app = app;

    public sealed record Call(string Path, IReadOnlyDictionary<string, string> Headers);

    public ConcurrentQueue<Call> Calls { get; } = new();

    public Uri BaseUrl => new(_app.Urls.Single() + "/");

    public static async Task<FakeNotifyServer> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var server = new FakeNotifyServer(app);
        app.MapPost("/{channel}", (HttpRequest request) =>
        {
            server.Calls.Enqueue(new Call(
                request.Path,
                request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase)));
            return Results.Accepted();
        });
        await app.StartAsync();
        return server;
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
