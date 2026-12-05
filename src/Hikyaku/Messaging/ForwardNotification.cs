using Hikyaku.Delivery;

namespace Hikyaku.Messaging;

/// <summary>
/// One delivery of a notification to one destination, sent locally by the event handler, see docs/design.md section 3.2.
/// The payload is rendered at delivery time, so the latest destination settings apply.
/// </summary>
public sealed class ForwardNotification : ICommand
{
    public Guid DestinationId { get; set; }

    public required Notification Notification { get; set; }
}
