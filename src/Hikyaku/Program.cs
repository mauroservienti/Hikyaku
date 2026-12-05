using Hikyaku;
using Hikyaku.Configuration;
using Hikyaku.Messaging;
using Hikyaku.Storage;

var (mode, remainingArgs) = HostingModeParser.Parse(args);

var builder = WebApplication.CreateBuilder(remainingArgs);
builder.Configuration.AddHikyakuEnvironmentVariables();
var settings = builder.AddHikyakuSettings();

var storage = new StorageConnectionFactory(settings);
builder.Services.AddSingleton(storage);
var endpointConfiguration = HikyakuEndpointConfiguration.Create(settings, storage);

if (mode != HostingMode.Run)
{
    // Setup creates the schema, then the NServiceBus installers create the queues and the outbox table in it.
    // Only these modes need rights to create queues or change the schema.
    await DatabaseSchema.CreateIfMissing(storage, settings.Database.Schema, settings.Database.CommandTimeout);
}

if (mode == HostingMode.Setup)
{
    // Runs the installers without starting the endpoint, then stops the application
    builder.Services.AddNServiceBusInstallers(options => options.ShutdownBehavior = InstallersShutdownBehavior.StopApplication);
}
else if (mode == HostingMode.SetupAndRun)
{
    // Runs the installers when the endpoint starts, then processes messages as usual
    endpointConfiguration.EnableInstallers();
}

builder.Services.AddNServiceBusEndpoint(endpointConfiguration);

var app = builder.Build();

app.MapGet("/health", () => Results.Ok());

await app.RunAsync();

public partial class Program;
