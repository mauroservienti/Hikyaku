namespace Hikyaku.Transports;

/// <param name="TransportType">A ServiceControl <c>TransportType</c> value, see docs/design.md section 4.3.</param>
/// <param name="ConnectionString">The connection string, in the same format ServiceControl uses.</param>
/// <param name="IncludeLearningTransport">Must be <c>true</c> to allow <c>LearningTransport</c>.</param>
public sealed record TransportOptions(string TransportType, string? ConnectionString, bool IncludeLearningTransport);
