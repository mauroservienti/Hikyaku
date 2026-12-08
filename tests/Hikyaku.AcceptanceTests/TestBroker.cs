using Testcontainers.RabbitMq;

namespace Hikyaku.AcceptanceTests;

/// <summary>
/// One RabbitMQ container, started the first time a test needs it. Each scenario gets its own virtual host, so
/// scenarios running in parallel don't receive each other's events.
/// </summary>
static class TestBroker
{
    const string UserName = "hikyaku";
    const string Password = "hikyaku";
    const int ManagementPort = 15672;

    static readonly Lazy<Task<RabbitMqContainer>> Container = new(StartContainer);

    /// <summary>A connection string for a new virtual host, in ServiceControl's format, with its management API option.</summary>
    public static async Task<string> NewVirtualHost()
    {
        var container = await Container.Value;
        var virtualHost = $"acceptance-{Guid.NewGuid():N}";

        await Exec(container, "rabbitmqctl", "add_vhost", virtualHost);
        await Exec(container, "rabbitmqctl", "set_permissions", "-p", virtualHost, UserName, ".*", ".*", ".*");

        // ManagementApiUrl is one of ServiceControl's own options: the container's management port is mapped to a
        // random one, so the transport can't infer it from the broker address
        return $"host={container.Hostname};port={container.GetMappedPublicPort(RabbitMqBuilder.RabbitMqPort)};virtualHost={virtualHost};" +
            $"username={UserName};password={Password};ManagementApiUrl=http://{container.Hostname}:{container.GetMappedPublicPort(ManagementPort)}";
    }

    /// <summary>The bindings in the connection string's virtual host, as "source -> destination".</summary>
    public static async Task<IReadOnlyList<string>> Bindings(string connectionString)
    {
        var virtualHost = connectionString.Split(';').Select(part => part.Split('=', 2)).Single(pair => pair[0] == "virtualHost")[1];
        var container = await Container.Value;
        var result = await container.ExecAsync(["rabbitmqctl", "list_bindings", "-q", "-p", virtualHost, "source_name", "destination_name"]);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"Listing the bindings failed: {result.Stderr}");
        }

        return [.. result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('\t'))
            .Where(parts => parts.Length == 2 && parts[0].Length > 0)
            .Select(parts => $"{parts[0]} -> {parts[1]}")];
    }

    public static async Task Stop()
    {
        if (Container.IsValueCreated)
        {
            await (await Container.Value).DisposeAsync();
        }
    }

    static async Task<RabbitMqContainer> StartContainer()
    {
        var container = new RabbitMqBuilder("rabbitmq:4-management")
            .WithUsername(UserName)
            .WithPassword(Password)
            .WithPortBinding(ManagementPort, assignRandomHostPort: true)
            .Build();
        await container.StartAsync();
        return container;
    }

    static async Task Exec(RabbitMqContainer container, params string[] command)
    {
        var result = await container.ExecAsync(command);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"'{string.Join(' ', command)}' failed: {result.Stderr}");
        }
    }

    /// <summary>The queues in the connection string's virtual host.</summary>
    public static async Task<IReadOnlyList<string>> Queues(string connectionString)
    {
        var virtualHost = connectionString.Split(';').Select(part => part.Split('=', 2)).Single(pair => pair[0] == "virtualHost")[1];
        var container = await Container.Value;
        var result = await container.ExecAsync(["rabbitmqctl", "list_queues", "-q", "-s", "-p", virtualHost, "name"]);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"Listing the queues failed: {result.Stderr}");
        }

        return [.. result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    }
}
