using Hikyaku.Configuration;
using Hikyaku.Transports;

namespace Hikyaku.Messaging;

/// <summary>Logs transport settings that work but weaken Hikyaku, see docs/design.md sections 4.3 and 4.4.</summary>
static partial class TransportWarnings
{
    public static void LogTransportWarnings(this WebApplication app, HikyakuSettings settings)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Hikyaku.Transport");
        foreach (var warning in TransportFactory.Warnings(settings.TransportOptions()))
        {
            LogWarning(logger, warning);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Warning}")]
    static partial void LogWarning(ILogger logger, string warning);
}
