namespace Hikyaku.Transports;

/// <summary>
/// Configures the Learning transport the way ServiceControl does, see docs/design.md section 4.3.
/// </summary>
static class LearningTransportFactory
{
    public static LearningTransport Create(TransportOptions options, string baseDirectory)
    {
        if (!options.IncludeLearningTransport)
        {
            throw new TransportConfigurationException(
                "The Learning transport is for development only. Set IncludeLearningTransport (HIKYAKU_INCLUDELEARNINGTRANSPORT) to true to use it.");
        }

        return new LearningTransport
        {
            StorageDirectory = FindStoragePath(options.ConnectionString, baseDirectory),
            RestrictPayloadSize = false,
            TransportTransactionMode = TransportTransactionMode.ReceiveOnly,
        };
    }

    /// <summary>
    /// The connection string is the storage directory, with environment variables expanded. When it's empty,
    /// the first folder up from <paramref name="baseDirectory"/> that contains a solution file is used.
    /// </summary>
    internal static string FindStoragePath(string? connectionString, string baseDirectory)
    {
        var storagePath = Environment.ExpandEnvironmentVariables(connectionString ?? "");
        if (!string.IsNullOrWhiteSpace(storagePath))
        {
            return storagePath;
        }

        for (var directory = new DirectoryInfo(baseDirectory); directory is not null; directory = directory.Parent)
        {
            if (directory.EnumerateFiles("*.sln").Any() || directory.EnumerateFiles("*.slnx").Any())
            {
                return Path.Combine(directory.FullName, ".learningtransport");
            }
        }

        throw new TransportConfigurationException(
            "Can't find the Learning transport storage directory: there's no solution file above the application directory. Set the connection string (HIKYAKU_CONNECTIONSTRING) to a directory path.");
    }
}
