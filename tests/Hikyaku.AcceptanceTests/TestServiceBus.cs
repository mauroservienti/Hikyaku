using Testcontainers.ServiceBus;

namespace Hikyaku.AcceptanceTests;

/// <summary>
/// One Azure Service Bus emulator, started the first time a test needs it. Each scenario gets its own hierarchy
/// namespace, a prefix for every entity, so scenarios running in parallel don't receive each other's events.
/// </summary>
static class TestServiceBus
{
    const int ManagementPort = 5300;

    static readonly Lazy<Task<ServiceBusContainer>> Container = new(StartContainer);

    /// <summary>A connection string in ServiceControl's format, with its own hierarchy namespace.</summary>
    public static async Task<string> NewHierarchyNamespace()
    {
        var container = await Container.Value;
        return $"{container.GetConnectionString().TrimEnd(';')};HierarchyNamespace=acceptance-{Guid.NewGuid():N}";
    }

    public static async Task Stop()
    {
        if (Container.IsValueCreated)
        {
            await (await Container.Value).DisposeAsync();
        }
    }

    static async Task<ServiceBusContainer> StartContainer()
    {
        var container = new ServiceBusBuilder("mcr.microsoft.com/azure-messaging/servicebus-emulator:latest")
            .WithAcceptLicenseAgreement(true)
            // With the emulator, the Azure SDK's administration client, which creates the queues, topics and
            // subscriptions, always calls port 5300 on the endpoint's host
            .WithPortBinding(ManagementPort, ManagementPort)
            .Build();
        await container.StartAsync();
        return container;
    }
}
