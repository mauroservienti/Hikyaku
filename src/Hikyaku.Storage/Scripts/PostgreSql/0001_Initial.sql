-- Destinations and rules, see docs/design.md section 6.
-- Secret values (URL, signing secret, header values) are stored encrypted, see section 5.4.
CREATE TABLE {schema}."Destinations" (
    "Id" uuid PRIMARY KEY,
    "Name" text NOT NULL,
    "Type" text NOT NULL,
    "Enabled" boolean NOT NULL,
    "IncludeExceptionText" boolean NOT NULL,
    "PayloadSchemaVersion" integer NOT NULL,
    "EncryptedUrl" text NOT NULL,
    "EncryptedSigningSecret" text NULL,
    "EncryptedHeaders" text NULL,
    "CreatedAt" timestamptz NOT NULL,
    "UpdatedAt" timestamptz NOT NULL,
    CONSTRAINT "UX_Destinations_Name" UNIQUE ("Name")
);

CREATE TABLE {schema}."Rules" (
    "Id" uuid PRIMARY KEY,
    "DestinationId" uuid NOT NULL REFERENCES {schema}."Destinations" ("Id") ON DELETE CASCADE,
    "Enabled" boolean NOT NULL,
    -- JSON array of event type names
    "EventTypes" text NOT NULL,
    -- Exact endpoint name or glob, e.g. Sales.*
    "EndpointPattern" text NULL,
    "MinimumSeverity" text NULL,
    "CreatedAt" timestamptz NOT NULL,
    "UpdatedAt" timestamptz NOT NULL
);

CREATE INDEX "IX_Rules_DestinationId" ON {schema}."Rules" ("DestinationId");

-- Last notified state per subject, see section 3.3
CREATE TABLE {schema}."SubjectStates" (
    "Kind" text NOT NULL,
    "SubjectKey" text NOT NULL,
    "Generation" timestamptz NULL,
    "LastEventType" text NOT NULL,
    "LastEventAt" timestamptz NULL,
    "UpdatedAt" timestamptz NOT NULL,
    "Version" integer NOT NULL,
    PRIMARY KEY ("Kind", "SubjectKey")
);

CREATE INDEX "IX_SubjectStates_UpdatedAt" ON {schema}."SubjectStates" ("UpdatedAt");

-- Delivery metadata only: no payload and no response body, see section 5.6
CREATE TABLE {schema}."DeliveryLog" (
    "Id" bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    "NotificationId" uuid NOT NULL,
    "DestinationId" uuid NOT NULL,
    "EventType" text NOT NULL,
    "Outcome" text NOT NULL,
    "Attempt" integer NOT NULL,
    "HttpStatus" integer NULL,
    "DurationMs" integer NULL,
    "ErrorCategory" text NULL,
    "RecordedAt" timestamptz NOT NULL
);

CREATE INDEX "IX_DeliveryLog_DestinationId_RecordedAt" ON {schema}."DeliveryLog" ("DestinationId", "RecordedAt");
CREATE INDEX "IX_DeliveryLog_RecordedAt" ON {schema}."DeliveryLog" ("RecordedAt");
