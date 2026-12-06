-- Who changed the configuration, and what, see docs/design.md section 5.7. Secret values are never recorded.
CREATE TABLE {schema}."AuditLog" (
    "Id" bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    "OccurredAt" timestamptz NOT NULL,
    "SubjectId" text NOT NULL,
    "SubjectName" text NOT NULL,
    "Action" text NOT NULL,
    "EntityType" text NOT NULL,
    "EntityId" text NOT NULL,
    -- JSON array of field names
    "ChangedFields" text NOT NULL
);

CREATE INDEX "IX_AuditLog_OccurredAt" ON {schema}."AuditLog" ("OccurredAt");
