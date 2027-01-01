using Hikyaku;
using Hikyaku.Api;
using Hikyaku.Configuration;
using Hikyaku.Delivery;
using Hikyaku.Delivery.Outbound;
using Hikyaku.Health;
using Hikyaku.Hosting;
using Hikyaku.Messaging;
using Hikyaku.Messaging.ServiceControlEvents;
using Hikyaku.Storage;
using Hikyaku.Ui;
using Microsoft.AspNetCore.DataProtection;

// In a container, Hikyaku is process 1, which ignores the abort that normally ends a process after an unhandled
// exception: it would spin forever instead of exiting, and the orchestrator would never restart it. Startup
// failures, such as invalid settings, end up here.
AppDomain.CurrentDomain.UnhandledException += (_, e) =>
{
    Console.Error.WriteLine($"Unhandled exception. {e.ExceptionObject}");
    Environment.Exit(1);
};

var (mode, remainingArgs) = HostingModeParser.Parse(args);

var builder = WebApplication.CreateBuilder(remainingArgs);
builder.Configuration.AddHikyakuEnvironmentVariables();
var settings = builder.AddHikyakuSettings();

if (mode == HostingMode.Unsubscribe)
{
    using var loggerFactory = LoggerFactory.Create(logging => logging
        .AddConfiguration(builder.Configuration.GetSection("Logging"))
        .AddConsole());
    return await Decommissioning.Unsubscribe(settings, loggerFactory);
}

var storage = new StorageConnectionFactory(settings.StorageType!.Value, settings.Database.ConnectionString);
// Through a factory, so the container disposes it, and its pooled connections, when Hikyaku stops
builder.Services.AddSingleton(_ => storage);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<NotificationFactory>();
builder.Services.AddSingleton<HandlerStorage>();
builder.Services.AddSingleton<StateChangeNotifier>();
builder.Services.AddSingleton<RuleCache>();

var outbound = settings.Outbound.ToOptions();
builder.Services.AddSingleton(outbound);
builder.Services.AddHttpClient(OutboundHttp.ClientName, client => client.Timeout = outbound.Timeout)
    .ConfigurePrimaryHttpMessageHandler(() => OutboundHttp.CreateHandler(outbound))
    .RemoveAllLoggers(); // the default loggers write destination URLs, which are secrets (design section 5.4)

// Destination secrets are encrypted with a key ring kept outside the database (design section 5.4)
var dataProtection = builder.Services.AddDataProtection().SetApplicationName("Hikyaku");
var keysDirectory = settings.DataProtection.KeysDirectory
    ?? (string.Equals(Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), "true", StringComparison.OrdinalIgnoreCase) ? "/keys" : null);
if (keysDirectory is not null)
{
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysDirectory));
}

builder.Services.AddSingleton<DestinationSecrets>();
builder.Services.AddSingleton<DestinationSender>();

builder.Services.AddSingleton<ErrorQueueRecorder>();
builder.Services.AddReadinessChecks();
var processingActivity = new ProcessingActivity(TimeProvider.System);
builder.Services.AddSingleton(processingActivity);

// Read once at startup (design section 5.2). --setup serves no requests, so it doesn't need ServiceControl.
var identityProvider = mode == HostingMode.Setup ? null : IdentityProvider.Resolve(settings);
builder.Services.AddHikyakuApi(settings, identityProvider);

// The API is mapped in every mode, and the health report endpoint needs the monitor. --setup doesn't run it.
builder.Services.AddSingleton<HealthMonitor>();
builder.Services.AddSingleton<ServiceControlReachability>();
builder.Services.AddHttpClient(HealthMonitor.ServiceControlClient, client => client.Timeout = HealthMonitor.ServiceControlTimeout);

if (mode != HostingMode.Setup)
{
    builder.Services.AddSingleton<RetentionCleanup>();
    builder.Services.AddHostedService(provider => provider.GetRequiredService<RetentionCleanup>());
    builder.Services.AddHostedService(provider => provider.GetRequiredService<HealthMonitor>());
}

// The recorder comes from the container, which is built after the endpoint is configured. Messages only fail once
// the endpoint has started, by which time the container exists.
ErrorQueueRecorder? errorQueueRecorder = null;
var endpointConfiguration = HikyakuEndpointConfiguration.Create(settings, storage, (message, cancellationToken) => errorQueueRecorder!.Record(message, cancellationToken), processingActivity, setupOnly: mode == HostingMode.Setup);

if (mode != HostingMode.Run)
{
    // Setup creates the schema and Hikyaku's tables, then the NServiceBus installers create the queues and the
    // outbox table. Only these modes need rights to create queues or change the schema.
    await SchemaInstaller.Install(storage, settings.Database.Schema, settings.Database.CommandTimeout);
}

// The two setup modes need different NServiceBus APIs:
// - AddNServiceBusInstallers runs the installers without ever starting the endpoint, even with
//   InstallersShutdownBehavior.Continue. That's right for --setup, which must not process any message.
// - EnableInstallers runs the installers as part of starting the endpoint, which then processes messages.
//   That's what --setup-and-run needs. It can't serve --setup: the endpoint would start receiving before stopping.
if (mode == HostingMode.Setup)
{
    // The installers API creates the persistence's tables, but leaves the transport's queues and exchanges to
    // EnableInstallers, which turns on the transport's infrastructure setup
    endpointConfiguration.EnableInstallers();
    builder.Services.AddNServiceBusInstallers(options => options.ShutdownBehavior = InstallersShutdownBehavior.StopApplication);
}
else if (mode == HostingMode.SetupAndRun)
{
    endpointConfiguration.EnableInstallers();
}

builder.Services.AddNServiceBusEndpoint(endpointConfiguration);

var app = builder.Build();
errorQueueRecorder = app.Services.GetRequiredService<ErrorQueueRecorder>();

app.LogAuthenticationMode(settings, identityProvider);
app.LogTransportWarnings(settings);

// First, so everything after it sees the original scheme, host and client address
app.UseReverseProxy(settings.ForwardedHeaders);
app.UseSecurityHeaders(identityProvider);
app.UseSpaFiles();

app.UseAuthentication();
app.UseAuthorization();

app.MapProbes();
app.MapHikyakuApi();
app.MapSpaFallback();

await app.RunAsync();
return 0;

public partial class Program;
