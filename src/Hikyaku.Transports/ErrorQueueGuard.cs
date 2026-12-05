namespace Hikyaku.Transports;

/// <summary>
/// Refuses an error queue that would make ServiceControl ingest Hikyaku's own failures, see docs/design.md section 4.2.
/// </summary>
public static class ErrorQueueGuard
{
    public static void Validate(string errorQueue, string endpointName, IEnumerable<string> serviceControlErrorQueues)
    {
        ArgumentNullException.ThrowIfNull(serviceControlErrorQueues);

        if (string.Equals(errorQueue, endpointName, StringComparison.OrdinalIgnoreCase))
        {
            throw new TransportConfigurationException($"ErrorQueue '{errorQueue}' is Hikyaku's own input queue. Use a dedicated queue such as 'hikyaku.error'.");
        }

        var clash = serviceControlErrorQueues.FirstOrDefault(queue => string.Equals(errorQueue, queue, StringComparison.OrdinalIgnoreCase));
        if (clash is not null)
        {
            throw new TransportConfigurationException(
                $"ErrorQueue '{errorQueue}' is a ServiceControl error queue. Hikyaku's failures would be ingested by ServiceControl and published back to Hikyaku in a loop. Use a dedicated queue such as 'hikyaku.error'.");
        }
    }
}
