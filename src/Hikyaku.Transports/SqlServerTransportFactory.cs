using System.Data.Common;
using NServiceBus.Transport.SqlServer;

namespace Hikyaku.Transports;

/// <summary>
/// Configures SQL Server the way ServiceControl does, so Hikyaku's subscriptions go in the table ServiceControl
/// publishes from, see docs/design.md section 4.4. Unlike ServiceControl, delayed delivery stays on: Hikyaku's retries
/// need it.
/// </summary>
static class SqlServerTransportFactory
{
    /// <summary>ServiceControl's own options, which SqlConnection would reject.</summary>
    public const string QueueSchema = "Queue Schema";
    public const string SubscriptionsTable = "Subscriptions Table";

    /// <summary>ServiceControl's queue length options: they don't apply to Hikyaku and are ignored.</summary>
    static readonly string[] Ignored = ["QueueLengthQueryDelayInterval", "QueueLengthQueryMaxDelayInterval"];

    const string DefaultSubscriptionTableName = "SubscriptionRouting";

    public static SqlServerTransport Create(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new TransportConfigurationException("SQL Server needs a connection string (HIKYAKU_CONNECTIONSTRING): use the one of the ServiceControl Error instance.");
        }

        DbConnectionStringBuilder builder;
        try
        {
            builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
        }
        catch (ArgumentException exception)
        {
            throw new TransportConfigurationException($"The SQL Server connection string isn't valid: {exception.Message}");
        }

        var schema = Remove(builder, QueueSchema);
        var subscriptionsTable = Remove(builder, SubscriptionsTable);
        foreach (var name in Ignored)
        {
            builder.Remove(name);
        }

        var transport = new SqlServerTransport(builder.ConnectionString)
        {
            TransportTransactionMode = TransportTransactionMode.ReceiveOnly,
        };

        if (schema is not null)
        {
            transport.DefaultSchema = schema;
            transport.Subscriptions.SubscriptionTableName = new SubscriptionTableName(DefaultSubscriptionTableName, schema);
        }

        if (subscriptionsTable is not null)
        {
            var address = SqlServerAddress.Parse(subscriptionsTable);
            transport.Subscriptions.SubscriptionTableName = new SubscriptionTableName(address.Table, address.Schema ?? schema, address.Catalog);
        }

        return transport;
    }

    static string? Remove(DbConnectionStringBuilder builder, string name)
    {
        if (!builder.TryGetValue(name, out var value))
        {
            return null;
        }

        builder.Remove(name);
        return string.IsNullOrWhiteSpace(value?.ToString()) ? null : value.ToString();
    }
}

/// <summary>
/// A <c>table@schema@catalog</c> address, parsed as the SQL Server transport and ServiceControl parse it: schema and
/// catalog are optional, and may be in brackets, which lets them contain <c>@</c>.
/// </summary>
sealed record SqlServerAddress(string Table, string? Schema, string? Catalog)
{
    public static SqlServerAddress Parse(string address)
    {
        ArgumentNullException.ThrowIfNull(address);

        var firstAt = address.IndexOf('@', StringComparison.Ordinal);
        if (firstAt == -1)
        {
            return new SqlServerAddress(address, null, null);
        }

        var table = address[..firstAt];
        var rest = NextPart(address[(firstAt + 1)..], out var schema);
        string? catalog = null;
        if (rest.Length > 0)
        {
            NextPart(rest, out catalog);
        }

        return new SqlServerAddress(table, Unquote(schema), Unquote(catalog));
    }

    static string NextPart(string address, out string part)
    {
        var rightBrackets = 0;
        for (var index = 1; index < address.Length; index++)
        {
            if (address[index] == '@' && (address[0] != '[' || rightBrackets % 2 == 1))
            {
                part = address[..index];
                return address[(index + 1)..];
            }

            if (address[index] == ']')
            {
                rightBrackets++;
            }
        }

        part = address;
        return "";
    }

    static string? Unquote(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var unquoted = name.StartsWith('[') && name.EndsWith(']') ? name[1..^1].Replace("]]", "]", StringComparison.Ordinal) : name;
        return string.IsNullOrWhiteSpace(unquoted) ? null : unquoted;
    }
}
