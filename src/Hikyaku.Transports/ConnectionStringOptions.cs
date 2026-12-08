using System.Data.Common;

namespace Hikyaku.Transports;

/// <summary>Reads <c>key=value;</c> options from a connection string, keys compared without case.</summary>
static class ConnectionStringOptions
{
    public static Dictionary<string, string> Read(string connectionString) =>
        new DbConnectionStringBuilder { ConnectionString = connectionString }
            .Cast<KeyValuePair<string, object>>()
            .ToDictionary(pair => pair.Key, pair => pair.Value.ToString() ?? "", StringComparer.OrdinalIgnoreCase);

    /// <summary>The option as a boolean: false when it's missing or isn't <c>true</c>, as in ServiceControl.</summary>
    public static bool Flag(this Dictionary<string, string> options, string name, bool whenMissing = false) =>
        options.TryGetValue(name, out var value) ? bool.TryParse(value, out var parsed) && parsed : whenMissing;
}
