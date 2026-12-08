using System.Data.Common;
using System.Reflection;

namespace Hikyaku.Storage;

/// <summary>
/// Creates Hikyaku's schema and applies the versioned SQL scripts in <c>Scripts/{engine}</c>, see docs/design.md section 4.7.
/// Scripts refer to the schema as <c>{schema}</c>, so the schema name stays configurable. Applied versions are recorded
/// in a <c>SchemaVersions</c> table, and each script runs in its own transaction.
/// </summary>
public static class SchemaInstaller
{
    const string SchemaToken = "{schema}";

    public static async Task<IReadOnlyList<string>> Install(StorageConnectionFactory storage, string schema, int commandTimeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);

        var scripts = Scripts(storage.Engine);
        if (scripts.Count == 0)
        {
            throw new NotSupportedException($"There are no schema scripts for {storage.Engine} yet.");
        }

        var dialect = Dialect.For(storage.Engine);
        var quotedSchema = dialect.Quote(schema);

        await using var connection = storage.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await Execute(connection, null, dialect.CreateSchema(schema, quotedSchema), commandTimeout, cancellationToken).ConfigureAwait(false);
        await Execute(connection, null, dialect.CreateJournal(quotedSchema), commandTimeout, cancellationToken).ConfigureAwait(false);

        var applied = await AppliedVersions(connection, dialect, quotedSchema, commandTimeout, cancellationToken).ConfigureAwait(false);
        var appliedNow = new List<string>();

        foreach (var script in scripts.Where(script => !applied.Contains(script.Version)))
        {
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            await Execute(connection, transaction, script.Sql.Replace(SchemaToken, quotedSchema, StringComparison.Ordinal), commandTimeout, cancellationToken).ConfigureAwait(false);

            await using (var record = connection.CreateCommand())
            {
                record.Transaction = transaction;
                record.CommandTimeout = commandTimeout;
                record.CommandText = $"""INSERT INTO {quotedSchema}.{dialect.Quote("SchemaVersions")} ({dialect.Quote("Version")}, {dialect.Quote("Name")}, {dialect.Quote("AppliedAt")}) VALUES (@version, @name, @appliedAt)""";
                AddParameter(record, "@version", script.Version);
                AddParameter(record, "@name", script.Name);
                AddParameter(record, "@appliedAt", DateTimeOffset.UtcNow);
                await record.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            appliedNow.Add(script.Name);
        }

        return appliedNow;
    }

    /// <summary>
    /// The names of the scripts not applied yet, which <c>--setup</c> would apply. Every script is pending while the
    /// schema has never been set up.
    /// </summary>
    public static async Task<IReadOnlyList<string>> Pending(StorageConnectionFactory storage, string schema, int commandTimeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);

        var dialect = Dialect.For(storage.Engine);
        var quotedSchema = dialect.Quote(schema);

        await using var connection = storage.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        var applied = await JournalExists(connection, schema, commandTimeout, cancellationToken).ConfigureAwait(false)
            ? await AppliedVersions(connection, dialect, quotedSchema, commandTimeout, cancellationToken).ConfigureAwait(false)
            : [];

        return [.. Scripts(storage.Engine).Where(script => !applied.Contains(script.Version)).Select(script => script.Name)];
    }

    static async Task<bool> JournalExists(DbConnection connection, string schema, int commandTimeout, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandTimeout = commandTimeout;
        command.CommandText = "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = @schema AND table_name = 'SchemaVersions'";
        AddParameter(command, "@schema", schema);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    internal static IReadOnlyList<SchemaScript> Scripts(DatabaseEngine engine)
    {
        var assembly = typeof(SchemaInstaller).Assembly;
        var prefix = $"{assembly.GetName().Name}.Scripts.{engine switch { DatabaseEngine.PostgreSQL => "PostgreSql", DatabaseEngine.SQLServer => "SqlServer", _ => engine.ToString() }}.";

        return [.. assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(".sql", StringComparison.Ordinal))
            .Select(name => SchemaScript.Load(assembly, name, name[prefix.Length..^".sql".Length]))
            .OrderBy(script => script.Version)];
    }

    static async Task<HashSet<int>> AppliedVersions(DbConnection connection, Dialect dialect, string quotedSchema, int commandTimeout, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandTimeout = commandTimeout;
        command.CommandText = $"SELECT {dialect.Quote("Version")} FROM {quotedSchema}.{dialect.Quote("SchemaVersions")}";

        var versions = new HashSet<int>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            versions.Add(reader.GetInt32(0));
        }

        return versions;
    }

    static async Task Execute(DbConnection connection, DbTransaction? transaction, string sql, int commandTimeout, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = commandTimeout;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}

/// <param name="Version">The number the script's name starts with, e.g. 1 for <c>0001_Initial</c>.</param>
sealed record SchemaScript(int Version, string Name, string Sql)
{
    public static SchemaScript Load(Assembly assembly, string resourceName, string name)
    {
        var separator = name.IndexOf('_', StringComparison.Ordinal);
        if (separator <= 0 || !int.TryParse(name.AsSpan(0, separator), System.Globalization.CultureInfo.InvariantCulture, out var version))
        {
            throw new InvalidOperationException($"Schema script '{name}' must be named <version>_<description>.sql.");
        }

        using var stream = assembly.GetManifestResourceStream(resourceName)!;
        using var reader = new StreamReader(stream);
        return new SchemaScript(version, name, reader.ReadToEnd());
    }
}

sealed class Dialect
{
    readonly DatabaseEngine engine;

    Dialect(DatabaseEngine engine) => this.engine = engine;

    public static Dialect For(DatabaseEngine engine) => new(engine);

    public string Quote(string identifier) => engine == DatabaseEngine.PostgreSQL
        ? $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
        : $"[{identifier.Replace("]", "]]", StringComparison.Ordinal)}]";

    public string CreateSchema(string schema, string quotedSchema) => engine == DatabaseEngine.PostgreSQL
        ? $"CREATE SCHEMA IF NOT EXISTS {quotedSchema}"
        : $"IF SCHEMA_ID(N'{schema.Replace("'", "''", StringComparison.Ordinal)}') IS NULL EXEC(N'CREATE SCHEMA {quotedSchema.Replace("'", "''", StringComparison.Ordinal)}')";

    public string CreateJournal(string quotedSchema) => engine == DatabaseEngine.PostgreSQL
        ? $"""
          CREATE TABLE IF NOT EXISTS {quotedSchema}."SchemaVersions" (
              "Version" integer PRIMARY KEY,
              "Name" text NOT NULL,
              "AppliedAt" timestamptz NOT NULL
          )
          """
        : $"""
          IF OBJECT_ID(N'{quotedSchema.Replace("'", "''", StringComparison.Ordinal)}.[SchemaVersions]', N'U') IS NULL
          CREATE TABLE {quotedSchema}.[SchemaVersions] (
              [Version] int NOT NULL PRIMARY KEY,
              [Name] nvarchar(200) NOT NULL,
              [AppliedAt] datetimeoffset NOT NULL
          )
          """;
}
