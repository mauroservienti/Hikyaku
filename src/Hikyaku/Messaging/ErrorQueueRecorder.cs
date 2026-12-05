using System.Diagnostics.Metrics;
using System.Text.Json;
using Hikyaku.Configuration;
using Hikyaku.Delivery;
using Hikyaku.Storage;
using Hikyaku.Storage.Entities;
using NServiceBus.Faults;

namespace Hikyaku.Messaging;

/// <summary>
/// Records every message moved to Hikyaku's error queue, so it's visible without access to the broker, and marks
/// exhausted deliveries in the delivery log, see docs/design.md sections 3.4 and 3.6. It runs in its own transaction,
/// because the failed handler's transaction has rolled back.
/// </summary>
sealed partial class ErrorQueueRecorder(HikyakuSettings settings, StorageConnectionFactory storage, TimeProvider timeProvider, ILogger<ErrorQueueRecorder> logger) : IDisposable
{
    static readonly JsonSerializerOptions BodyOptions = new() { PropertyNameCaseInsensitive = true };

    readonly Meter meter = new("Hikyaku");
    Counter<long>? unrecorded;

    public async Task Record(FailedMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        try
        {
            var now = timeProvider.GetUtcNow();
            var (entry, exhausted) = Describe(message, now);

            await using var connection = storage.CreateConnection();
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using var db = HikyakuDbContext.Create(storage.Engine, settings.Database.Schema, connection, transaction, settings.Database.CommandTimeout);

            db.ErrorQueueEntries.Add(entry);
            if (exhausted is not null)
            {
                db.DeliveryLog.Add(exhausted);
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A failure to record must not affect moving the message; it's logged and counted instead
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            LogUnrecorded(logger, exception, message.MessageId);
            (unrecorded ??= meter.CreateCounter<long>("hikyaku.error_queue.unrecorded")).Add(1);
        }
    }

    public void Dispose() => meter.Dispose();

    internal static (ErrorQueueEntry Entry, DeliveryLogEntry? Exhausted) Describe(FailedMessage message, DateTimeOffset now)
    {
        var messageType = MessageType(message.Headers);
        var entry = new ErrorQueueEntry
        {
            MessageId = message.MessageId,
            MessageType = messageType,
            MovedAt = now,
            ExceptionType = message.Exception?.GetType().FullName,
            ExceptionMessage = Redaction.Redact(message.Exception?.Message),
        };

        if (messageType == typeof(ForwardNotification).FullName)
        {
            entry.Kind = ErrorQueueEntryKind.Delivery;
            var delivery = TryDeserialize<ForwardNotification>(message.Body);
            if (delivery is null)
            {
                return (entry, null);
            }

            entry.DestinationId = delivery.DestinationId;
            entry.NotificationId = delivery.Notification.NotificationId;
            entry.EventType = delivery.Notification.EventType;

            return (entry, new DeliveryLogEntry
            {
                NotificationId = delivery.Notification.NotificationId,
                DestinationId = delivery.DestinationId,
                EventType = delivery.Notification.EventType,
                Outcome = DeliveryOutcome.Exhausted,
                Attempt = message.Headers.TryGetValue(Headers.DelayedRetries, out var retries) && int.TryParse(retries, out var count) ? count + 1 : 1,
                HttpStatus = (message.Exception as DeliveryRetryException)?.HttpStatus,
                ErrorCategory = "RetriesExhausted",
                RecordedAt = now,
            });
        }

        entry.Kind = ErrorQueueEntryKind.Event;
        entry.EventType = messageType?[(messageType.LastIndexOf('.') + 1)..];
        entry.Subject = EventSubject(message.Body);
        return (entry, null);
    }

    static string? MessageType(Dictionary<string, string> headers) =>
        headers.TryGetValue(Headers.EnclosedMessageTypes, out var types) && !string.IsNullOrEmpty(types)
            ? types.Split(';')[0].Split(',')[0].Trim()
            : null;

    /// <summary>The failed message ID, custom check or endpoint the event is about.</summary>
    static string? EventSubject(ReadOnlyMemory<byte> body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            foreach (var name in (string[])["FailedMessageId", "CustomCheckId", "EndpointName"])
            {
                if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                {
                    return value.GetString();
                }
            }

            return root.TryGetProperty("FailedMessagesIds", out var ids) && ids.ValueKind == JsonValueKind.Array
                ? $"{ids.GetArrayLength()} failed messages"
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static T? TryDeserialize<T>(ReadOnlyMemory<byte> body) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(body.Span, BodyOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Message {MessageId} was moved to the error queue, but recording it failed")]
    static partial void LogUnrecorded(ILogger logger, Exception exception, string messageId);
}
