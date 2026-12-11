using Hikyaku.Delivery;
using Hikyaku.Storage.Entities;

namespace Hikyaku.Messaging.RateLimiting;

/// <summary>
/// One delivery to a rate-limited destination, sent locally by the event handler to the destination's
/// <see cref="DestinationRateLimitSaga"/> instead of a <see cref="ForwardNotification"/>, see docs/design.md section
/// 3.5. It carries the destination's limit, so the saga doesn't read configuration.
/// </summary>
public sealed class RequestDelivery : ICommand
{
    public Guid DestinationId { get; set; }

    public required Notification Notification { get; set; }

    public required RateLimit RateLimit { get; set; }
}
