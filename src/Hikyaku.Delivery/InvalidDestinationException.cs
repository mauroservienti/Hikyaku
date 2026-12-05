namespace Hikyaku.Delivery;

/// <summary>
/// A destination's configuration can't be used, e.g. its URL fails validation. Deliveries that fail with it are
/// recorded as <c>Blocked</c> and not retried, see docs/design.md section 3.4.
/// </summary>
public sealed class InvalidDestinationException : Exception
{
    public InvalidDestinationException()
    {
    }

    public InvalidDestinationException(string message) : base(message)
    {
    }

    public InvalidDestinationException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
