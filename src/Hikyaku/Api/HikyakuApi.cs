using System.Text.Json.Serialization;
using Hikyaku.Api.AuditLog;
using Hikyaku.Api.Deliveries;
using Hikyaku.Api.ErrorQueue;
using Hikyaku.Api.Destinations;
using Hikyaku.Api.Rules;
using Hikyaku.Configuration;

namespace Hikyaku.Api;

/// <summary>The configuration API under <c>/api</c>, see docs/design.md section 7.</summary>
static class HikyakuApi
{
    public static void AddHikyakuApi(this IServiceCollection services, HikyakuSettings settings, IdentityProvider? identityProvider)
    {
        services.AddApiAuthentication(settings, identityProvider);
        if (identityProvider is not null)
        {
            services.AddSingleton(identityProvider);
        }

        services.AddProblemDetails();
        services.AddScoped<ApiDatabase>();
        services.AddScoped<AuditTrail>();
        services.AddSingleton<DestinationEditor>();
        services.AddSingleton<AuditLogCleanup>();
        services.AddHostedService(provider => provider.GetRequiredService<AuditLogCleanup>());
        services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
    }

    public static void MapHikyakuApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");
        api.MapDestinations();
        api.MapRules();
        api.MapDeliveries();
        api.MapErrorQueue();
        api.MapAuditLog();
        api.MapAuthConfiguration();
    }
}
