using Hikyaku.Delivery;
using Hikyaku.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hikyaku.ApiTests;

/// <summary>
/// Hikyaku running in-process on the given engine, with its own schema, Learning transport folder and key ring.
/// </summary>
sealed class ApiHost : IAsyncDisposable
{
    readonly string directory = Path.Combine(Path.GetTempPath(), "hikyaku-api-tests", Guid.NewGuid().ToString("N"));
    readonly string schema = TestDatabases.NewSchema();
    readonly StorageConnectionFactory storage;
    readonly WebApplicationFactory<Program> factory;

    ApiHost(DatabaseEngine engine, bool authenticationEnabled, bool allowLoopback, IReadOnlyDictionary<string, string?>? settings)
    {
        Engine = engine;
        storage = TestDatabases.Storage(engine);
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging => logging.AddProvider(Logs));
            builder.UseSetting("Hikyaku:TransportType", "LearningTransport");
            builder.UseSetting("Hikyaku:IncludeLearningTransport", "true");
            builder.UseSetting("Hikyaku:ConnectionString", Path.Combine(directory, "transport"));
            builder.UseSetting("Hikyaku:StorageType", engine.ToString());
            builder.UseSetting("Hikyaku:Database:ConnectionString", TestDatabases.ConnectionString(engine));
            builder.UseSetting("Hikyaku:Database:Schema", schema);
            builder.UseSetting("Hikyaku:DataProtection:KeysDirectory", Path.Combine(directory, "keys"));
            builder.UseSetting("Hikyaku:Authentication:Enabled", authenticationEnabled ? "true" : "false");
            if (allowLoopback)
            {
                // For a receiver in the test, which doesn't use TLS
                builder.UseSetting("Hikyaku:Outbound:AllowHttp", "true");
                builder.UseSetting("Hikyaku:Outbound:AllowedNetworks", "127.0.0.1/32");
            }

            foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
            {
                builder.UseSetting(key, value);
            }
        });
    }

    public DatabaseEngine Engine { get; }

    /// <summary>What Hikyaku logged.</summary>
    public CapturedLogs Logs { get; } = new();

    /// <summary>Hikyaku's schema, unquoted.</summary>
    public string Schema => schema;

    public HttpClient Client { get; private set; } = null!;

    public IServiceProvider Services => factory.Services;

    /// <summary>The same key ring as Hikyaku, to seed and check encrypted secrets.</summary>
    public DestinationSecrets Secrets => Services.GetRequiredService<DestinationSecrets>();

    /// <param name="settings">More Hikyaku settings, e.g. <c>Hikyaku:Authentication:Source</c>; they win over the defaults.</param>
    public static async Task<ApiHost> Start(DatabaseEngine engine, bool authenticationEnabled = false, bool allowLoopback = false, IReadOnlyDictionary<string, string?>? settings = null)
    {
        var host = new ApiHost(engine, authenticationEnabled, allowLoopback, settings);
        try
        {
            await SchemaInstaller.Install(host.storage, host.schema, commandTimeout: 30);
            host.Client = host.factory.CreateClient();
            return host;
        }
        catch
        {
            // Hikyaku can refuse to start, which some tests expect
            await host.DisposeAsync();
            throw;
        }
    }

    public async Task<T> Use<T>(Func<HikyakuDbContext, Task<T>> action)
    {
        // The context doesn't own the connection, so both are disposed here
        await using var connection = storage.CreateConnection();
        await connection.OpenAsync();
        await using var db = HikyakuDbContext.Create(Engine, schema, connection);
        return await action(db);
    }

    public async ValueTask DisposeAsync()
    {
        Client?.Dispose();
        await factory.DisposeAsync();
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
