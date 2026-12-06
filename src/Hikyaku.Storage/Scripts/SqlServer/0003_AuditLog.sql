-- Who changed the configuration, and what, see docs/design.md section 5.7. Secret values are never recorded.
CREATE TABLE {schema}.[AuditLog] (
    [Id] bigint IDENTITY(1, 1) NOT NULL PRIMARY KEY,
    [OccurredAt] datetimeoffset NOT NULL,
    [SubjectId] nvarchar(200) NOT NULL,
    [SubjectName] nvarchar(200) NOT NULL,
    [Action] nvarchar(50) NOT NULL,
    [EntityType] nvarchar(50) NOT NULL,
    [EntityId] nvarchar(100) NOT NULL,
    -- JSON array of field names
    [ChangedFields] nvarchar(max) NOT NULL
);

CREATE INDEX [IX_AuditLog_OccurredAt] ON {schema}.[AuditLog] ([OccurredAt]);
