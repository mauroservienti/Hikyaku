namespace Hikyaku.Transports;

public sealed class TransportConfigurationException : Exception
{
    public TransportConfigurationException()
    {
    }

    public TransportConfigurationException(string message) : base(message)
    {
    }

    public TransportConfigurationException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
