using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Hikyaku.ApiTests;

/// <summary>
/// ServiceControl's anonymous <c>/api/authentication/configuration</c> endpoint on the loopback interface, answering
/// with the given JSON.
/// </summary>
sealed class StubServiceControl : IAsyncDisposable
{
    readonly WebApplication app;

    StubServiceControl(WebApplication app) => this.app = app;

    public Uri Url { get; private set; } = null!;

    public static async Task<StubServiceControl> Start(object configuration)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        var serviceControl = new StubServiceControl(builder.Build());
        serviceControl.app.MapGet("/api/authentication/configuration", () => Results.Json(configuration));
        await serviceControl.app.StartAsync();
        serviceControl.Url = new Uri(serviceControl.app.Urls.Single());

        return serviceControl;
    }

    public async ValueTask DisposeAsync() => await app.DisposeAsync();
}
