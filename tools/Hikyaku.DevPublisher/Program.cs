using Hikyaku.DevPublisher;
using Hikyaku.Transports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// Publishes sample ServiceControl integration events on the Learning transport, for local development.
// Usage: dotnet run --project tools/Hikyaku.DevPublisher -- [EventType|all] [count] [--storage <directory>]

var argsList = args.ToList();
string? storageDirectory = null;
var storageIndex = argsList.IndexOf("--storage");
if (storageIndex >= 0)
{
    if (storageIndex + 1 >= argsList.Count)
    {
        return Usage("--storage needs a directory.");
    }

    storageDirectory = argsList[storageIndex + 1];
    argsList.RemoveRange(storageIndex, 2);
}

var eventType = argsList.ElementAtOrDefault(0) ?? "all";
var count = argsList.Count > 1 && int.TryParse(argsList[1], out var parsed) && parsed > 0 ? parsed : 1;

var factories = eventType.Equals("all", StringComparison.OrdinalIgnoreCase)
    ? SampleEvents.All.Values.ToList()
    : SampleEvents.All.TryGetValue(eventType, out var factory) ? [factory] : null;

if (factories is null)
{
    return Usage($"Unknown event type '{eventType}'.");
}

// Publish as ServiceControl does: JSON, events by namespace convention, from ServiceControl's endpoint name
var endpointConfiguration = new EndpointConfiguration("Particular.ServiceControl");
endpointConfiguration.UseTransport(TransportFactory.Create(new TransportOptions(TransportFactory.LearningTransport, storageDirectory, IncludeLearningTransport: true)));
endpointConfiguration.UseSerialization<SystemJsonSerializer>();
endpointConfiguration.Conventions().DefiningEventsAs(type => type.Namespace?.StartsWith("ServiceControl.Contracts", StringComparison.Ordinal) ?? false);
endpointConfiguration.SendOnly();

var builder = Host.CreateApplicationBuilder();
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddNServiceBusEndpoint(endpointConfiguration);

using var host = builder.Build();
await host.StartAsync();
try
{
    var session = host.Services.GetRequiredService<IMessageSession>();

    for (var i = 0; i < count; i++)
    {
        foreach (var create in factories)
        {
            var message = create();
            await session.Publish(message);
            Console.WriteLine($"Published {message.GetType().Name}");
        }
    }
}
finally
{
    await host.StopAsync();
}

return 0;

static int Usage(string error)
{
    Console.Error.WriteLine(error);
    Console.Error.WriteLine("Usage: Hikyaku.DevPublisher [EventType|all] [count] [--storage <directory>]");
    Console.Error.WriteLine($"Event types: {string.Join(", ", SampleEvents.All.Keys)}");
    return 1;
}
