namespace Hikyaku.Delivery.Outbound;

/// <summary>
/// A delivery was refused by the SSRF guard. Deliveries that fail with it are recorded as <c>Blocked</c> and not
/// retried, see docs/design.md section 3.4.
/// </summary>
public sealed class OutboundRequestBlockedException : Exception
{
    public OutboundRequestBlockedException()
    {
    }

    public OutboundRequestBlockedException(string message) : base(message)
    {
    }

    public OutboundRequestBlockedException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
