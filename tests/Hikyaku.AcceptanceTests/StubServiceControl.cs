using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Hikyaku.AcceptanceTests;

/// <summary>
/// Stands in for ServiceControl's HTTP API, which Hikyaku's health check calls: it answers every request, and can stop
/// and start again on the same address.
/// </summary>
sealed class StubServiceControl : IAsyncDisposable
{
    WebApplication? app;

    StubServiceControl(Uri url) => Url = url;

    public Uri Url { get; }

    public static async Task<StubServiceControl> Start()
    {
        var app = await Run("http://127.0.0.1:0");
        return new StubServiceControl(new Uri(app.Urls.Single())) { app = app };
    }

    public async Task Stop()
    {
        if (app is not null)
        {
            await app.DisposeAsync();
            app = null;
        }
    }

    public async Task Restart() => app ??= await Run(Url.AbsoluteUri);

    static async Task<WebApplication> Run(string url)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls(url);
        builder.Logging.ClearProviders();

        var app = builder.Build();
        app.Run(context =>
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        });
        await app.StartAsync();
        return app;
    }

    public ValueTask DisposeAsync() => new(Stop());
}
