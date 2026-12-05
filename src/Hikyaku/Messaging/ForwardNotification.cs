using Hikyaku.Delivery;

namespace Hikyaku.Messaging;

/// <summary>
/// One delivery of a notification to one destination, sent locally by the event handler, see docs/design.md section 3.2.
/// The payload is rendered at delivery time, so the latest destination settings apply.
/// </summary>
/// <remarks>
/// The message carries the whole notification rather than its ID because notifications aren't stored:
/// the delivery log keeps metadata only, so there is nothing to load by ID. The record is small, and
/// carrying it keeps the event handler to one write and the delivery handler free of a lookup.
/// </remarks>
public sealed class ForwardNotification : ICommand
{
    public Guid DestinationId { get; set; }

    public required Notification Notification { get; set; }
}
