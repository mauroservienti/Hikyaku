-- Messages moved to Hikyaku's error queue, see docs/design.md section 3.6
CREATE TABLE {schema}.[ErrorQueueEntries] (
    [Id] bigint IDENTITY(1, 1) NOT NULL PRIMARY KEY,
    [MessageId] nvarchar(200) NOT NULL,
    [Kind] nvarchar(50) NOT NULL,
    [MessageType] nvarchar(500) NULL,
    [MovedAt] datetimeoffset NOT NULL,
    [DestinationId] uniqueidentifier NULL,
    [NotificationId] uniqueidentifier NULL,
    [EventType] nvarchar(100) NULL,
    [Subject] nvarchar(400) NULL,
    [ExceptionType] nvarchar(500) NULL,
    [ExceptionMessage] nvarchar(max) NULL,
    [AcknowledgedAt] datetimeoffset NULL,
    [AcknowledgedBy] nvarchar(200) NULL
);

CREATE INDEX [IX_ErrorQueueEntries_AcknowledgedAt] ON {schema}.[ErrorQueueEntries] ([AcknowledgedAt]);
