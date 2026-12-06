-- Destinations and rules, see docs/design.md section 6.
-- Secret values (URL, signing secret, header values) are stored encrypted, see section 5.4.
CREATE TABLE {schema}.[Destinations] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [Name] nvarchar(200) NOT NULL,
    [Type] nvarchar(50) NOT NULL,
    [Enabled] bit NOT NULL,
    [IncludeExceptionText] bit NOT NULL,
    [PayloadSchemaVersion] int NOT NULL,
    [EncryptedUrl] nvarchar(max) NOT NULL,
    [EncryptedSigningSecret] nvarchar(max) NULL,
    [EncryptedHeaders] nvarchar(max) NULL,
    [CreatedAt] datetimeoffset NOT NULL,
    [UpdatedAt] datetimeoffset NOT NULL,
    CONSTRAINT [UX_Destinations_Name] UNIQUE ([Name])
);

CREATE TABLE {schema}.[Rules] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [DestinationId] uniqueidentifier NOT NULL REFERENCES {schema}.[Destinations] ([Id]) ON DELETE CASCADE,
    [Enabled] bit NOT NULL,
    -- JSON array of event type names
    [EventTypes] nvarchar(max) NOT NULL,
    -- Exact endpoint name or glob, e.g. Sales.*
    [EndpointPattern] nvarchar(400) NULL,
    [MinimumSeverity] nvarchar(50) NULL,
    [CreatedAt] datetimeoffset NOT NULL,
    [UpdatedAt] datetimeoffset NOT NULL
);

CREATE INDEX [IX_Rules_DestinationId] ON {schema}.[Rules] ([DestinationId]);

-- Last notified state per subject, see section 3.3.
-- The key is at most 900 bytes, SQL Server's limit for a clustered index key: 50 + 400 characters.
CREATE TABLE {schema}.[SubjectStates] (
    [Kind] nvarchar(50) NOT NULL,
    [SubjectKey] nvarchar(400) NOT NULL,
    [Generation] datetimeoffset NULL,
    [LastEventType] nvarchar(100) NOT NULL,
    [LastEventAt] datetimeoffset NULL,
    [UpdatedAt] datetimeoffset NOT NULL,
    [Version] int NOT NULL,
    PRIMARY KEY ([Kind], [SubjectKey])
);

CREATE INDEX [IX_SubjectStates_UpdatedAt] ON {schema}.[SubjectStates] ([UpdatedAt]);

-- Delivery metadata only: no payload and no response body, see section 5.6
CREATE TABLE {schema}.[DeliveryLog] (
    [Id] bigint IDENTITY(1, 1) NOT NULL PRIMARY KEY,
    [NotificationId] uniqueidentifier NOT NULL,
    [DestinationId] uniqueidentifier NOT NULL,
    [EventType] nvarchar(100) NOT NULL,
    [Outcome] nvarchar(50) NOT NULL,
    [Attempt] int NOT NULL,
    [HttpStatus] int NULL,
    [DurationMs] int NULL,
    [ErrorCategory] nvarchar(100) NULL,
    [RecordedAt] datetimeoffset NOT NULL
);

CREATE INDEX [IX_DeliveryLog_DestinationId_RecordedAt] ON {schema}.[DeliveryLog] ([DestinationId], [RecordedAt]);
CREATE INDEX [IX_DeliveryLog_RecordedAt] ON {schema}.[DeliveryLog] ([RecordedAt]);
