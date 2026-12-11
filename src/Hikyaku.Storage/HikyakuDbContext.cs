using System.Data.Common;
using System.Text.Json;
using Hikyaku.Storage.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hikyaku.Storage;

/// <summary>
/// Data access for Hikyaku's tables. The schema is created by <see cref="SchemaInstaller"/>, not by EF Core, and its
/// name is set at runtime, see docs/design.md section 4.7.
/// </summary>
public sealed class HikyakuDbContext(DbContextOptions<HikyakuDbContext> options, string schema) : DbContext(options)
{
    public string Schema { get; } = schema;

    public DbSet<Destination> Destinations => Set<Destination>();

    public DbSet<Rule> Rules => Set<Rule>();

    public DbSet<SubjectState> SubjectStates => Set<SubjectState>();

    public DbSet<DeliveryLogEntry> DeliveryLog => Set<DeliveryLogEntry>();

    public DbSet<ErrorQueueEntry> ErrorQueueEntries => Set<ErrorQueueEntry>();

    public DbSet<AuditLogEntry> AuditLog => Set<AuditLogEntry>();

    /// <summary>
    /// Creates a context on an existing connection, and enlists it in <paramref name="transaction"/> when given.
    /// Handlers pass the outbox's connection and transaction, so their writes commit with the outbox record.
    /// </summary>
    public static HikyakuDbContext Create(DatabaseEngine engine, string schema, DbConnection connection, DbTransaction? transaction = null, int commandTimeout = 30)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var builder = new DbContextOptionsBuilder<HikyakuDbContext>()
            .ReplaceService<IModelCacheKeyFactory, SchemaModelCacheKeyFactory>();

        _ = engine switch
        {
            DatabaseEngine.PostgreSQL => builder.UseNpgsql(connection, npgsql => npgsql.CommandTimeout(commandTimeout)),
            DatabaseEngine.SQLServer => builder.UseSqlServer(connection, sql => sql.CommandTimeout(commandTimeout)),
            _ => throw new ArgumentOutOfRangeException(nameof(engine), engine, null),
        };

        var context = new HikyakuDbContext(builder.Options, schema);
        if (transaction is not null)
        {
            context.Database.UseTransaction(transaction);
        }

        return context;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Destination>(entity =>
        {
            entity.ToTable("Destinations");
            entity.Property(d => d.Type).HasConversion<string>();
            entity.ComplexProperty(d => d.RateLimit, rateLimit =>
            {
                rateLimit.Property(r => r.Count).HasColumnName("RateLimitCount");
                rateLimit.Property(r => r.Window).HasColumnName("RateLimitWindowSeconds").HasConversion(window => (int)window.TotalSeconds, seconds => TimeSpan.FromSeconds(seconds));
                rateLimit.Property(r => r.Mode).HasColumnName("RateLimitMode").HasConversion<string>();
                rateLimit.Property(r => r.MaxDelay).HasColumnName("RateLimitMaxDelaySeconds").HasConversion(delay => delay.HasValue ? (int?)(int)delay.Value.TotalSeconds : null, seconds => seconds.HasValue ? TimeSpan.FromSeconds(seconds.Value) : null);
            });
            entity.HasMany(d => d.Rules).WithOne().HasForeignKey(r => r.DestinationId);
        });

        modelBuilder.Entity<Rule>(entity =>
        {
            entity.ToTable("Rules");
            entity.Property(r => r.EventTypes).HasJsonConversion();
        });

        modelBuilder.Entity<SubjectState>(entity =>
        {
            entity.ToTable("SubjectStates");
            entity.HasKey(s => new { s.Kind, s.SubjectKey });
            entity.Property(s => s.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<DeliveryLogEntry>(entity =>
        {
            entity.ToTable("DeliveryLog");
            entity.Property(e => e.Outcome).HasConversion<string>();
        });

        modelBuilder.Entity<ErrorQueueEntry>(entity =>
        {
            entity.ToTable("ErrorQueueEntries");
            entity.Property(e => e.Kind).HasConversion<string>();
        });

        modelBuilder.Entity<AuditLogEntry>(entity =>
        {
            entity.ToTable("AuditLog");
            entity.Property(e => e.Action).HasConversion<string>();
            entity.Property(e => e.ChangedFields).HasJsonConversion();
        });
    }

    /// <summary>
    /// EF Core caches one model per context type. The schema is part of the model, so it's part of the key too.
    /// </summary>
    sealed class SchemaModelCacheKeyFactory : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) =>
            (context.GetType(), ((HikyakuDbContext)context).Schema, context.Database.ProviderName, designTime);
    }
}

static class StringListConversion
{
    /// <summary>Stores a list of strings as a JSON array.</summary>
    public static PropertyBuilder<List<string>> HasJsonConversion(this PropertyBuilder<List<string>> property) =>
        property.HasConversion(
            list => JsonSerializer.Serialize(list, JsonSerializerOptions.Default),
            json => JsonSerializer.Deserialize<List<string>>(json, JsonSerializerOptions.Default) ?? new List<string>(),
            new ValueComparer<List<string>>(
                (left, right) => (left ?? new List<string>()).SequenceEqual(right ?? new List<string>()),
                list => list.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode(StringComparison.Ordinal))),
                list => list.ToList()));
}
