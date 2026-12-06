using Hikyaku.Delivery;
using Hikyaku.Storage;
using Hikyaku.Storage.Entities;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hikyaku.AcceptanceTests;

/// <summary>
/// Everything one test needs: its own database schema on the given engine, Learning transport folder and key ring, a stub receiver,
/// a running Hikyaku process, and a ServiceControl stand-in that publishes events to it.
/// </summary>
sealed class AcceptanceScenario : IAsyncDisposable
{
    static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(60);

    readonly string directory = Path.Combine(Path.GetTempPath(), "hikyaku-acceptance", Guid.NewGuid().ToString("N"));
    readonly DatabaseEngine engine;
    readonly string schema = TestDatabases.NewSchema();
    readonly StorageConnectionFactory storage;
    DestinationSecrets secrets = null!;
    IHost? serviceControl;

    AcceptanceScenario(DatabaseEngine engine)
    {
        this.engine = engine;
        storage = TestDatabases.Storage(engine);
    }

    public StubReceiver Receiver { get; private set; } = null!;

    public HikyakuProcess Hikyaku { get; private set; } = null!;

    string TransportDirectory => Path.Combine(directory, "transport");

    string KeysDirectory => Path.Combine(directory, "keys");

    /// <param name="allowLoopback">
    /// Allows deliveries to the stub receiver. Without it, the SSRF guard blocks them, as it does in production.
    /// HTTP is always allowed, because the stub receiver doesn't use TLS.
    /// </param>
    public static async Task<AcceptanceScenario> Start(DatabaseEngine engine, bool allowLoopback = true)
    {
        var scenario = new AcceptanceScenario(engine);
        try
        {
            await scenario.Initialize(allowLoopback);
            return scenario;
        }
        catch
        {
            await scenario.DisposeAsync();
            throw;
        }
    }

    async Task Initialize(bool allowLoopback)
    {
        Directory.CreateDirectory(TransportDirectory);
        Directory.CreateDirectory(KeysDirectory);

        // The same key ring and application name as Hikyaku, so it can decrypt the destinations seeded here
        secrets = new DestinationSecrets(DataProtectionProvider.Create(new DirectoryInfo(KeysDirectory), builder => builder.SetApplicationName("Hikyaku")));

        Receiver = await StubReceiver.Start();

        var environment = new Dictionary<string, string>
        {
            ["HIKYAKU_TRANSPORTTYPE"] = "LearningTransport",
            ["HIKYAKU_INCLUDELEARNINGTRANSPORT"] = "true",
            ["HIKYAKU_CONNECTIONSTRING"] = TransportDirectory,
            ["HIKYAKU_STORAGETYPE"] = engine.ToString(),
            ["HIKYAKU_DATABASE_CONNECTIONSTRING"] = TestDatabases.ConnectionString(engine),
            ["HIKYAKU_DATABASE_SCHEMA"] = schema,
            ["HIKYAKU_DATAPROTECTION_KEYSDIRECTORY"] = KeysDirectory,
            ["HIKYAKU_SERVICEPULSEURL"] = "https://servicepulse.example.com/",
            ["HIKYAKU_OUTBOUND_ALLOWHTTP"] = "true",
        };

        if (allowLoopback)
        {
            environment["HIKYAKU_OUTBOUND_ALLOWEDNETWORKS_0"] = "127.0.0.1/32";
        }

        Hikyaku = await HikyakuProcess.Start(environment);
    }

    /// <summary>
    /// Adds an enabled webhook destination with one rule for <paramref name="eventTypes"/>. Hikyaku has already
    /// created the schema; it reads the rules when the first event arrives.
    /// </summary>
    public async Task<Guid> AddWebhook(Uri url, string[] eventTypes, string? signingSecret = null, IReadOnlyDictionary<string, string>? headers = null)
    {
        var now = DateTimeOffset.UtcNow;
        var destination = new Destination
        {
            Id = Guid.NewGuid(),
            Name = $"Webhook {url.AbsolutePath}",
            Type = DestinationType.Webhook,
            Enabled = true,
            EncryptedUrl = secrets.Protect(url.AbsoluteUri),
            EncryptedSigningSecret = signingSecret is null ? null : secrets.Protect(signingSecret),
            EncryptedHeaders = headers is null ? null : secrets.ProtectHeaders(headers),
            CreatedAt = now,
            UpdatedAt = now,
        };
        destination.Rules.Add(new Rule
        {
            Id = Guid.NewGuid(),
            Enabled = true,
            EventTypes = [.. eventTypes],
            CreatedAt = now,
            UpdatedAt = now,
        });

        await Use(db =>
        {
            db.Destinations.Add(destination);
            return db.SaveChangesAsync();
        });

        return destination.Id;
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
        endpointConfiguration.UseTransport(new LearningTransport { StorageDirectory = TransportDirectory });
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
