using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Hikyaku.AcceptanceTests;

/// <summary>
/// A webhook receiver on the loopback interface. A request to <c>/{status}/{name}</c> is answered with that status code;
/// 503 answers also carry <c>Retry-After: 1</c>, so retries in tests take a second instead of minutes.
/// </summary>
sealed class StubReceiver : IAsyncDisposable
{
    readonly WebApplication app;
    readonly ConcurrentQueue<ReceivedRequest> requests = new();

    StubReceiver(WebApplication app) => this.app = app;

    public Uri BaseAddress { get; private set; } = null!;

    public IReadOnlyList<ReceivedRequest> Requests => [.. requests];

    /// <param name="name">Tells destinations apart when several share a status code.</param>
    public Uri UrlFor(int status, string name = "destination") => new(BaseAddress, FormattableString.Invariant($"/{status}/{name}"));

    public IReadOnlyList<ReceivedRequest> RequestsTo(Uri url) => [.. Requests.Where(request => request.Path == url.AbsolutePath)];

    public static async Task<StubReceiver> Start()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        var receiver = new StubReceiver(builder.Build());
        receiver.app.MapPost("/{status:int}/{name}", receiver.Receive);
        await receiver.app.StartAsync();
        receiver.BaseAddress = new Uri(receiver.app.Urls.Single());

        return receiver;
    }

    async Task<IResult> Receive(int status, HttpRequest request)
    {
        using var reader = new StreamReader(request.Body);
        var body = await reader.ReadToEndAsync(request.HttpContext.RequestAborted);
        var headers = request.Headers.ToDictionary(header => header.Key, header => header.Value.ToString(), StringComparer.OrdinalIgnoreCase);
        requests.Enqueue(new ReceivedRequest(request.Path, headers, body));

        if (status == StatusCodes.Status503ServiceUnavailable)
        {
            request.HttpContext.Response.Headers.RetryAfter = "1";
        }

        return Results.StatusCode(status);
    }

    public async ValueTask DisposeAsync() => await app.DisposeAsync();
}

sealed record ReceivedRequest(string Path, IReadOnlyDictionary<string, string> Headers, string Body);
