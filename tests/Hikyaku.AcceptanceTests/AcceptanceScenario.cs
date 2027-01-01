using System.Net.Http.Json;
using System.Text.Json;
using Hikyaku.Storage;
using Hikyaku.Storage.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Hikyaku.Transports;

namespace Hikyaku.AcceptanceTests;

/// <summary>The transport a scenario runs on, as ServiceControl would.</summary>
enum TestTransport
{
    Learning,
    /// <summary>Quorum queues, conventional routing, on the <see cref="TestBroker"/> container.</summary>
    RabbitMQ,
    /// <summary>On the SQL Server test database, with the scenario's own queue schema.</summary>
    SQLServer,
    /// <summary>One topic per event, on the <see cref="TestServiceBus"/> emulator.</summary>
    AzureServiceBus,
}

/// <summary>
/// Everything one test needs: its own database schema on the given engine, transport (a Learning transport folder or a
/// RabbitMQ virtual host) and key ring, a stub receiver, a running Hikyaku process, and a ServiceControl stand-in that
/// publishes events to it.
/// </summary>
sealed class AcceptanceScenario : IAsyncDisposable
{
    static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(60);

    readonly string directory = Path.Combine(Path.GetTempPath(), "hikyaku-acceptance", Guid.NewGuid().ToString("N"));
    readonly DatabaseEngine engine;
    readonly TestTransport transport;
    readonly string schema = TestDatabases.NewSchema();
    readonly StorageConnectionFactory storage;
    HttpClient? api;
    IHost? serviceControl;
    string? connectionString;
    Dictionary<string, string> environment = [];

    AcceptanceScenario(DatabaseEngine engine, TestTransport transport)
    {
        this.engine = engine;
        this.transport = transport;
        storage = TestDatabases.Storage(engine);
    }

    public StubReceiver Receiver { get; private set; } = null!;

    public HikyakuProcess Hikyaku { get; private set; } = null!;

    string TransportDirectory => Path.Combine(directory, "transport");

    string TransportType => transport switch
    {
        TestTransport.RabbitMQ => TransportFactory.RabbitMQQuorumConventionalRouting,
        TestTransport.SQLServer => TransportFactory.SQLServer,
        TestTransport.AzureServiceBus => TransportFactory.AzureServiceBus,
        _ => TransportFactory.LearningTransport,
    };

    string KeysDirectory => Path.Combine(directory, "keys");

    /// <param name="allowLoopback">
    /// Allows deliveries to the stub receiver. Without it, the SSRF guard blocks them, as it does in production.
    /// HTTP is always allowed, because the stub receiver doesn't use TLS.
    /// </param>
    /// <param name="settings">More environment variables for Hikyaku, added to the scenario's own.</param>
    public static async Task<AcceptanceScenario> Start(DatabaseEngine engine, bool allowLoopback = true, TestTransport transport = TestTransport.Learning, IReadOnlyDictionary<string, string>? settings = null)
    {
        var scenario = new AcceptanceScenario(engine, transport);
        try
        {
            await scenario.Initialize(allowLoopback, settings);
            return scenario;
        }
        catch
        {
            await scenario.DisposeAsync();
            throw;
        }
    }

    async Task Initialize(bool allowLoopback, IReadOnlyDictionary<string, string>? settings)
    {
        Directory.CreateDirectory(TransportDirectory);
        Directory.CreateDirectory(KeysDirectory);

        Receiver = await StubReceiver.Start();

        connectionString = transport switch
        {
            TestTransport.RabbitMQ => await TestBroker.NewVirtualHost(),
            TestTransport.SQLServer => await TestDatabases.NewQueueSchema(),
            TestTransport.AzureServiceBus => await TestServiceBus.NewHierarchyNamespace(),
            _ => TransportDirectory,
        };

        var environment = new Dictionary<string, string>
        {
            ["HIKYAKU_TRANSPORTTYPE"] = TransportType,
            ["HIKYAKU_INCLUDELEARNINGTRANSPORT"] = "true",
            ["HIKYAKU_CONNECTIONSTRING"] = connectionString,
            ["HIKYAKU_STORAGETYPE"] = engine.ToString(),
            ["HIKYAKU_DATABASE_CONNECTIONSTRING"] = TestDatabases.ConnectionString(engine),
            ["HIKYAKU_DATABASE_SCHEMA"] = schema,
            ["HIKYAKU_DATAPROTECTION_KEYSDIRECTORY"] = KeysDirectory,
            ["HIKYAKU_SERVICEPULSEURL"] = "https://servicepulse.example.com/",
            ["HIKYAKU_OUTBOUND_ALLOWHTTP"] = "true",
            // The tests configure Hikyaku through its API, as an anonymous admin
            ["HIKYAKU_AUTHENTICATION_ENABLED"] = "false",
        };

        if (allowLoopback)
        {
            environment["HIKYAKU_OUTBOUND_ALLOWEDNETWORKS"] = "127.0.0.1/32";
        }

        foreach (var (name, value) in settings ?? new Dictionary<string, string>())
        {
            environment[name] = value;
        }

        this.environment = environment;
        Hikyaku = await HikyakuProcess.Start(environment);
        api = new HttpClient { BaseAddress = Hikyaku.Url };
    }

    /// <summary>
    /// Adds an enabled webhook destination with one rule for <paramref name="eventTypes"/>, through the API.
    /// </summary>
    public async Task<Guid> AddWebhook(Uri url, string[] eventTypes, string? signingSecret = null, IReadOnlyDictionary<string, string>? headers = null, string? endpointPattern = null, object? rateLimit = null)
    {
        var destination = await Send(HttpMethod.Post, "/api/destinations", new
        {
            name = $"Webhook {url.AbsolutePath}",
            type = "Webhook",
            url = url.AbsoluteUri,
            signingSecret,
            headers,
            rateLimit,
        });
        var destinationId = destination.GetProperty("id").GetGuid();

        await Send(HttpMethod.Post, "/api/rules", new { destinationId, eventTypes, endpointPattern });

        return destinationId;
    }

    /// <summary>Enables or disables a destination through the API, keeping its other settings.</summary>
    public async Task SetEnabled(Guid destinationId, bool enabled)
    {
        var destination = await Send(HttpMethod.Get, $"/api/destinations/{destinationId}");

        await Send(HttpMethod.Put, $"/api/destinations/{destinationId}", new
        {
            name = destination.GetProperty("name").GetString(),
            type = destination.GetProperty("type").GetString(),
            enabled,
            includeExceptionText = destination.GetProperty("includeExceptionText").GetBoolean(),
        });
    }

    async Task<JsonElement> Send(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await api!.SendAsync(request);
        var content = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"{method} {path} answered {(int)response.StatusCode}: {content}");
        }

        using var json = JsonDocument.Parse(content);
        return json.RootElement.Clone();
    }

    /// <summary>The transport connection string Hikyaku uses.</summary>
    public string ConnectionString => connectionString!;

    /// <summary>Stops Hikyaku, then runs it with <c>--unsubscribe</c> and the same settings.</summary>
    public async Task<(int ExitCode, string Output)> Unsubscribe()
    {
        await Hikyaku.DisposeAsync();
        return await HikyakuProcess.Unsubscribe(environment);
    }

    /// <summary>Publishes the events as ServiceControl does: JSON, from its endpoint, on the shared transport.</summary>
    public async Task Publish(params object[] events)
    {
        serviceControl ??= await StartServiceControl();
        var session = serviceControl.Services.GetRequiredService<IMessageSession>();

        foreach (var message in events)
        {
            await session.Publish(message);
        }
    }

    async Task<IHost> StartServiceControl()
    {
        var endpointConfiguration = new EndpointConfiguration("Particular.ServiceControl");
        // ServiceControl applies the same connection string options as Hikyaku, such as ManagementApiUrl or Queue Schema
        endpointConfiguration.UseTransport(transport == TestTransport.Learning
            ? new LearningTransport { StorageDirectory = TransportDirectory }
            : TransportFactory.Create(new TransportOptions(TransportType, connectionString, IncludeLearningTransport: false)));
        endpointConfiguration.UseSerialization<SystemJsonSerializer>();
        endpointConfiguration.Conventions().DefiningEventsAs(type => type.Namespace?.StartsWith("ServiceControl.Contracts", StringComparison.Ordinal) ?? false);
        endpointConfiguration.SendOnly();

        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddNServiceBusEndpoint(endpointConfiguration);

        var host = builder.Build();
        await host.StartAsync();
        return host;
    }

    /// <summary>Waits until the delivery log satisfies <paramref name="condition"/>, and returns it.</summary>
    public async Task<IReadOnlyList<DeliveryLogEntry>> WaitForDeliveryLog(Func<IReadOnlyList<DeliveryLogEntry>, bool> condition)
    {
        var deadline = DateTime.UtcNow + WaitTimeout;
        while (true)
        {
            var entries = await DeliveryLog();
            if (condition(entries))
            {
                return entries;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"The delivery log didn't reach the expected state within {WaitTimeout}. It has {entries.Count} entries: {string.Join(", ", entries.Select(entry => $"{entry.Outcome}/{entry.Attempt}"))}.{Environment.NewLine}Hikyaku's output:{Environment.NewLine}{Hikyaku.Output}");
            }

            await Task.Delay(250);
        }
    }

    public Task<List<DeliveryLogEntry>> DeliveryLog() =>
        Use(db => db.DeliveryLog.AsNoTracking().OrderBy(entry => entry.Id).ToListAsync());

    public Task<List<ErrorQueueEntry>> ErrorQueueEntries() =>
        Use(db => db.ErrorQueueEntries.AsNoTracking().OrderBy(entry => entry.Id).ToListAsync());

    /// <summary>
    /// Waits until Hikyaku's input queue has no messages left, so a test can check that something didn't happen.
    /// The Learning transport keeps messages being processed (<c>.pending</c>) and waiting for a delayed retry
    /// (<c>.delayed</c>) inside the queue's folder, so an empty folder means nothing is left to do.
    /// </summary>
    public async Task WaitUntilIdle()
    {
        if (transport != TestTransport.Learning)
        {
            throw new NotSupportedException("WaitUntilIdle reads the Learning transport's folders.");
        }

        var queue = Path.Combine(TransportDirectory, "Hikyaku");
        if (!Directory.Exists(queue))
        {
            throw new InvalidOperationException($"Hikyaku's queue isn't at '{queue}'.");
        }

        var deadline = DateTime.UtcNow + WaitTimeout;

        // Twice in a row, so a message moving between folders isn't missed
        var idleChecks = 0;
        while (idleChecks < 2)
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Hikyaku's queue wasn't empty within {WaitTimeout}.");
            }

            await Task.Delay(500);
            idleChecks = HasPendingMessages(queue) ? 0 : idleChecks + 1;
        }
    }

    // Bodies stay behind briefly after their message is processed
    static bool HasPendingMessages(string queue) =>
        Directory.EnumerateFiles(queue, "*", SearchOption.AllDirectories)
            .Any(file => !file.Contains($"{Path.DirectorySeparatorChar}.bodies{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    async Task<T> Use<T>(Func<HikyakuDbContext, Task<T>> action)
    {
        // The context doesn't own the connection, so both are disposed here
        await using var connection = storage.CreateConnection();
        await connection.OpenAsync();
        await using var db = HikyakuDbContext.Create(engine, schema, connection);
        return await action(db);
    }

    public async ValueTask DisposeAsync()
    {
        api?.Dispose();

        if (serviceControl is not null)
        {
            await serviceControl.StopAsync();
            serviceControl.Dispose();
        }

        if (Hikyaku is not null)
        {
            await Hikyaku.DisposeAsync();
        }

        if (Receiver is not null)
        {
            await Receiver.DisposeAsync();
        }

        await storage.DisposeAsync();

        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temporary folder doesn't fail the test
        }
    }
}
