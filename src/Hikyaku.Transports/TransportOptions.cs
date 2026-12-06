namespace Hikyaku.Transports;

/// <param name="TransportType">A ServiceControl <c>TransportType</c> value, see docs/design.md section 4.3.</param>
/// <param name="ConnectionString">The connection string, in the same format ServiceControl uses.</param>
/// <param name="IncludeLearningTransport">Must be <c>true</c> to allow <c>LearningTransport</c>.</param>
public sealed record TransportOptions(string TransportType, string? ConnectionString, bool IncludeLearningTransport)
{
    /// <summary>
    /// The full names of the events the endpoint subscribes to. Azure Service Bus needs them when ServiceControl
    /// publishes on a single topic (<c>TopicName=</c>), see docs/design.md section 4.4.
    /// </summary>
    public IReadOnlyCollection<string> SubscribedEvents { get; init; } = [];

    /// <summary>
    /// ServiceControl's custom Azure Service Bus topology, as JSON: the value of
    /// <c>ServiceControl_Transport_ASBS_Topology</c>.
    /// </summary>
    public string? AzureServiceBusTopology { get; init; }
}
