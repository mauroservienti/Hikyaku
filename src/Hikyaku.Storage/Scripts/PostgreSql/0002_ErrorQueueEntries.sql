-- Messages moved to Hikyaku's error queue, see docs/design.md section 3.6
CREATE TABLE {schema}."ErrorQueueEntries" (
    "Id" bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    "MessageId" text NOT NULL,
    "Kind" text NOT NULL,
    "MessageType" text NULL,
    "MovedAt" timestamptz NOT NULL,
    "DestinationId" uuid NULL,
    "NotificationId" uuid NULL,
    "EventType" text NULL,
    "Subject" text NULL,
    "ExceptionType" text NULL,
    "ExceptionMessage" text NULL,
    "AcknowledgedAt" timestamptz NULL,
    "AcknowledgedBy" text NULL
);

CREATE INDEX "IX_ErrorQueueEntries_AcknowledgedAt" ON {schema}."ErrorQueueEntries" ("AcknowledgedAt");
