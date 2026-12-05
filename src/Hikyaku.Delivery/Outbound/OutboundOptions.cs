using System.Net;

namespace Hikyaku.Delivery.Outbound;

/// <summary>
/// Settings for outbound deliveries, see docs/design.md section 5.5.
/// </summary>
public sealed class OutboundOptions
{
    /// <summary>Allows plain HTTP destinations. For development only.</summary>
    public bool AllowHttp { get; set; }

    /// <summary>Networks deliveries may reach even though they're private, e.g. an on-premises webhook receiver.</summary>
    public IReadOnlyList<IPNetwork> AllowedNetworks { get; set; } = [];

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
}
