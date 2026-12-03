# Hikyaku: design

Status: draft, v1 scope
Last updated: 2026-12-03

Hikyaku (飛脚, the Edo-period courier) is a standalone tool that subscribes to the integration events ServiceControl publishes and forwards them to external services such as Zapier. Administrators configure where events go through a web UI.

## 1. Goals and non-goals

### Goals (v1)

- Subscribe to every ServiceControl integration event on the transport ServiceControl already uses.
- Let admins define **destinations** (Zapier, generic webhook) and **rules** (which events go to which destination) in a web UI.
- Reuse the ServiceControl configuration wherever possible: transport settings and the OIDC setup.
- Be safe by default: no message bodies or headers leave the system, secrets are write-only and encrypted, outbound calls are protected against SSRF.
- Protect downstream cost (Zapier bills per task) with per-destination rate limits.
- Process each notification once per destination, using the NServiceBus outbox.
- Run as a single container, or as a plain .NET process, alongside ServiceControl. Storage is SQL Server or PostgreSQL, the same engines ServiceControl 7 supports.

### Non-goals (v1)

- Transports other than Learning, RabbitMQ, Azure Service Bus and SQL Server.
- Connecting to more than one transport or ServiceControl instance from a single Hikyaku instance.
- Forwarding message bodies or headers.
- Storing delivered payloads (the delivery history keeps metadata only).
- Digest notifications, Slack/Teams/email destinations, payload templating.
- ServicePulse links for versions before 2.0.
- Replaying exhausted deliveries. The UI lists them; they stay in `hikyaku.error`.
- Running more than one Hikyaku instance against the same storage (scale-out).
- Built-in user accounts: OIDC only.

## 2. Context: ServiceControl integration events

ServiceControl publishes NServiceBus events, defined in the [`ServiceControl.Contracts`](https://www.nuget.org/packages/ServiceControl.Contracts/) package, when something it monitors changes state ([docs](https://docs.particular.net/servicecontrol/contracts)):

| Event | Raised when | Severity in Hikyaku |
| --- | --- | --- |
| `MessageFailed` | A message lands in the error queue | error |
| `HeartbeatStopped` | An endpoint instance misses its heartbeat grace period | error |
| `HeartbeatRestored` | Heartbeats resume | resolved |
| `CustomCheckFailed` | A custom check moves to fail | warning |
| `CustomCheckSucceeded` | A custom check moves to pass | resolved |
| `FailedMessagesArchived` | Failed messages are archived | info |
| `FailedMessagesUnArchived` | Archived messages are restored | info |
| `MessageFailureResolvedByRetry` | A retried message succeeds | resolved |
| `MessageFailureResolvedManually` | A failure is marked resolved in ServicePulse | resolved |
| `MessageEditedAndRetried` | A message is edited and retried | info |

Facts that shape the design:

- **Publishing is off by default from ServiceControl 7.** `ServiceControl/EnableExternalIntegrationsPublishing` must be `true` on the Error instance and on every ingestion-only worker. A worker without it silently publishes nothing for the failures it ingests.
- **Events are JSON and don't implement `IEvent`.** The subscriber must use `SystemJsonSerializer` and a convention that treats the `ServiceControl.Contracts` namespace as events.
- **Events are sent in batches, and duplicates are expected.** ServiceControl stores a dispatch request per event, then a background loop publishes them in batches and deletes the requests afterwards. If the process stops partway through a batch, or the delete fails, the whole batch is published again. Every publish gets a **new NServiceBus message ID**, so subscribers can't detect re-sends by message ID (section 3.3).
- **Some events can be lost.** If a single `Publish` call fails, ServiceControl logs "Failed dispatching external integration event", raises an `ExternalIntegrationEventFailedToBePublished` event (visible in ServicePulse), and drops that event without retrying. Hikyaku can't detect this.
- **`MessageFailed` is rebuilt when it's published.** The dispatch request holds only the failed message ID. The event is built from the failed message's **latest** processing attempt at publish time, so a re-send can show a newer failure than the original. All other events are built from data stored with the request.
- **The subscriber needs its own error queue.** If it shares ServiceControl's error queue, a failure to process `MessageFailed` creates a new `MessageFailed` and the loop never ends.
- **Subscribers must be decommissioned properly.** Otherwise subscription-based transports keep trying to deliver to them.

## 3. Architecture overview

One ASP.NET Core process hosts three components:

```mermaid
flowchart LR
    SC[ServiceControl<br/>Error instance] -- integration events --> T[(Transport)]
    T --> EP

    subgraph Hikyaku process
        EP[NServiceBus endpoint<br/>event handlers] -- SendLocal<br/>ForwardNotification --> T2[(own queue)]
        T2 --> DH[Delivery handler]
        API[HTTP API<br/>JWT bearer] --- DB[(SQL Server /<br/>PostgreSQL)]
        EP --- DB
        DH --- DB
        SPA[SPA static files]
    end

    DH -- HTTPS --> Z[Zapier / webhook]
    U[Admin browser] -- OIDC + bearer --> API
    U --> SPA
    U -. sign-in .-> IdP[Identity provider]
```

- **Endpoint**: the NServiceBus endpoint. It subscribes to the events, applies the rules and fans out one `ForwardNotification` per matching destination.
- **Delivery handler**: performs a single HTTP delivery, with NServiceBus recoverability providing retries and backoff.
- **API + SPA**: an HTTP API protected by JWT bearer tokens, plus the SPA's static files served by the same host. One origin means no CORS configuration.

Storage is SQL Server or PostgreSQL (section 4.7). One database holds:

- the NServiceBus outbox, managed by SQL Persistence;
- Hikyaku's own tables, managed by EF Core: destinations, rules, subject state (3.3), the delivery log, rate-limit counters and the config audit log.

Both handlers run with the outbox enabled. Each handler's EF Core writes and its outgoing messages commit in one database transaction.

### 3.1 Event flow

```mermaid
sequenceDiagram
    participant SC as ServiceControl
    participant H as Event handler
    participant DB as Database
    participant Q as Hikyaku queue
    participant D as Delivery handler
    participant Z as Destination

    SC->>H: MessageFailed (maybe a re-send with a new message ID)
    Note over H,DB: outbox: already processed this message ID? skip
    H->>DB: update "last event received"
    H->>DB: compare with subject state (3.3)
    alt state unchanged or event stale
        H->>DB: record "Duplicate" metric, stop
    else state changed
        H->>DB: update subject state
        H->>DB: load enabled rules (cached)
        H->>Q: SendLocal ForwardNotification x N (one per destination)
    end
    Note over H,Q: outbox commits the writes and the outgoing messages<br/>in one transaction, then dispatches
    Q->>D: ForwardNotification
    Note over D,DB: outbox: already processed this message ID? skip
    D->>DB: rate-limit read (no lock)
    D->>Z: POST JSON (SSRF-guarded HttpClient)
    alt 2xx
        D->>DB: delivery log "Delivered" + rate-limit increment
    else 408 / 429 / 5xx / timeout
        D-->>Q: throw, transaction rolls back, delayed retry
    else other 4xx
        D->>DB: delivery log "Rejected" (no retry)
    end
    Note over D,DB: outbox commits the writes and the outbox record together
```

Why fan out to local messages instead of calling HTTP inside the event handler:

- If one destination fails, retrying it doesn't re-deliver to the destinations that already succeeded.
- Each destination gets its own retry schedule and delivery record.
- Normalizing and rule matching happen once per event.

### 3.2 Normalized notification

Each handler maps its event to a single internal `Notification` record. Later stages and the outbound payload use only this record, never the raw event.

```text
Notification
  NotificationId   Guid      assigned once by the event handler, see 3.3
  EventType        string    e.g. "MessageFailed"
  Severity         enum      error | warning | info | resolved
  OccurredAt       DateTimeOffset
  EndpointName     string?
  Host             string?
  HostId           Guid?
  MessageType      string?   (MessageFailed)
  FailedMessageId  string?   (MessageFailed and related events)
  ExceptionType    string?   (MessageFailed)
  ExceptionMessage string?   (MessageFailed, only forwarded if the destination allows it)
  CustomCheckId    string?
  Category         string?
  FailureReason    string?   (CustomCheckFailed, only forwarded if the destination allows it)
  MessageCount     int?      (archive and unarchive events)
  ServicePulseUrl  string?   deep link, when Hikyaku:ServicePulseUrl is set
```

`ForwardNotification { DestinationId, Notification }` carries the normalized record. The handler renders the payload at delivery time, so the latest destination settings apply. If a destination was disabled or deleted, the message is dropped and the drop is logged.

### 3.3 Duplicate handling

Duplicates have three sources:

1. **The transport redelivers a message with the same ID,** e.g. after a crash before the receive was acknowledged. The outbox drops these, in both handlers.
2. **ServiceControl re-sends a batch with new message IDs** (section 2). The outbox can't recognize these. The event handler detects them by comparing each event with the last notified state of its subject, described below.
3. **A crash after the remote call succeeded but before the transaction committed.** Only the receiver can handle this one (see "What the outbox can't cover").

#### Why content keys aren't enough

Five events carry no timestamp, only message IDs: `MessageFailureResolvedByRetry`, `MessageFailureResolvedManually`, `MessageEditedAndRetried`, `FailedMessagesArchived` and `FailedMessagesUnArchived`. A re-sent copy of one of them looks exactly like a real repeat, e.g. a message that fails, is resolved, fails again and is resolved again. Keys built from content plus a dedupe window would suppress the second "resolved". So Hikyaku notifies on **state changes** instead.

#### Subject state

The event handler keeps the last notified state of each **subject** in a `SubjectState` table:

| Subject | Key | State kept |
| --- | --- | --- |
| Failed message | `FailedMessageId` | `Generation`: `TimeOfFailure` of the latest `MessageFailed` seen; `LastEventType` |
| Endpoint instance | `EndpointName` + `HostId` | `LastEventType` (stopped or restored), `LastEventAt` |
| Custom check | `CustomCheckId` + `HostId` | `LastEventType` (failed or succeeded), `LastEventAt` |

Rules, applied before fan-out:

| Event | Notify when | Otherwise |
| --- | --- | --- |
| `MessageFailed` | `TimeOfFailure` is newer than the stored `Generation`, or there's no row. Set `Generation = TimeOfFailure`, `LastEventType = MessageFailed` | Duplicate or stale: skip |
| `MessageFailureResolvedByRetry`, `MessageFailureResolvedManually`, `MessageEditedAndRetried` | `LastEventType` differs from this event, or there's no row. Set `LastEventType` | Same event within the same failure generation: skip |
| `FailedMessagesArchived`, `FailedMessagesUnArchived` | The rule above holds for **at least one** of the listed IDs. Update every listed ID; `MessageCount` is the number of IDs that changed | No ID changed: skip |
| `HeartbeatStopped`, `HeartbeatRestored` | `DetectedAt` / `RestoredAt` is newer than `LastEventAt`, or there's no row | Duplicate or stale: skip |
| `CustomCheckFailed`, `CustomCheckSucceeded` | `FailedAt` / `SucceededAt` is newer than `LastEventAt`, or there's no row | Duplicate or stale: skip |

How the rules handle the cases found in ServiceControl's code:

- **Re-sent event:** it matches the stored state and is skipped.
- **A message fails, is resolved, fails, is resolved again:** the second `MessageFailed` starts a new generation, so the second resolve is a change and is notified. Archive, unarchive, archive also notifies every time.
- **Re-sent `MessageFailed` with a newer failure:** `MessageFailed` is rebuilt from the latest attempt at publish time. A re-send that shows a newer failure is a new generation and is notified once. Two failures of the same message published in one batch produce identical events, and the second is skipped. The outcome is one notification for the latest failure.
- **Stale `MessageFailed` after the failure was resolved:** a re-sent batch may arrive after newer events, because transport ordering isn't guaranteed. Its `TimeOfFailure` isn't newer than the stored generation, so it's skipped.
- **Out-of-order timestamp-less events,** e.g. a re-sent "archived" arriving after "unarchived": they look like a change and are notified. Under the rules, unexpected ordering can cause an extra notification, but never suppresses a real one.
- **Known limit:** the same timestamp-less event happening twice in a row with nothing in between, e.g. two `MessageEditedAndRetried` for the same failure with no new failure in between, is notified once.
- **First event for an unknown subject,** e.g. a failure that happened before Hikyaku was installed: no row exists, so it's notified and a row is created.

Mechanics:

- **Same transaction as the fan-out.** State changes commit in the event handler's outbox transaction, together with the outgoing `ForwardNotification` messages. Either both happen or neither.
- **Concurrent events for the same subject** are serialized by optimistic concurrency on the row (a row version, or a unique insert for new subjects). The losing transaction rolls back, is retried, and re-evaluates against the committed state.
- **Bulk archive events** can list thousands of IDs. The handler reads and upserts their rows in set-based statements, not one row at a time.
- **Retention:** failed-message rows expire 45 days after their last update. 45 days is the longest `ErrorRetentionPeriod` ServiceControl allows, so the failed message itself is gone from ServiceControl by then. Endpoint and custom-check rows are few and are kept. A very late re-send for an expired row is notified again.
- **Notification ID.** The event handler gives each notification a random `NotificationId`. It's stored in the outgoing messages, so delivery retries and outbox redeliveries keep it. It's sent as the `Idempotency-Key` header and as `notificationId` in the payload.
- **The delivery handler does no state checks.** Its only duplicates are transport redeliveries of the same `ForwardNotification`, which its outbox drops. Fan-out messages use normal NServiceBus message IDs.
- **Test sends** bypass the event handler and the subject state.
- **Deliveries that end in `hikyaku.error` leave no outbox record,** because their transaction never committed. That's correct: a later redelivery of one of them is a new attempt.

#### What the outbox can't cover

The HTTP call isn't part of the database transaction. If the process crashes after the destination returns 2xx but before the outbox commits, the message is retried and the destination is called again. Generic webhooks receive the `NotificationId` in an `Idempotency-Key` header, which stays the same across retries, so receivers can dedupe themselves. Zapier has no such mechanism, so a rare duplicate Zap run is possible.

#### Keeping the transaction short

The outbox opens its transaction before the handler runs, and it stays open during the HTTP call (up to the 10s timeout). To avoid holding locks during that time, the delivery handler makes **no writes before the HTTP call**. It only reads, at read-committed isolation, and writes the delivery log and the rate-limit counter afterwards.

### 3.4 Retries and failure classification

The delivery handler uses a custom recoverability policy:

| Outcome | Action |
| --- | --- |
| 2xx | Success |
| 408, 429, 5xx, timeout, connection error | Delayed retry. Honour `Retry-After` when present; default schedule 10s, 1m, 5m, 15m, 1h |
| Other 4xx | Permanent: recorded as `Rejected`, message completed, no retry |
| SSRF guard refusal, invalid configuration | Permanent: recorded as `Blocked`, message completed |
| Retries exhausted | Message moves to `hikyaku.error`, recorded as `Exhausted` |

- **`Delivered`, `Rejected` and `Blocked`** are written inside the handler, so they commit with the outbox record.
- **A retry rolls back everything,** so failed attempts leave nothing in the delivery log. Each retry is logged and counted in metrics instead.
- **`Exhausted`** is written in its own transaction by a `MessageSentToErrorQueue` notification, because the handler's transaction has rolled back by then.

`hikyaku.error` is deliberately **not** ServiceControl's error queue (see section 2). The UI lists exhausted deliveries. Replaying them is out of scope for v1 (section 1).

### 3.5 Rate limiting

Each destination has an optional limit: at most N deliveries per window, e.g. 20 per 10 minutes. Over the limit, deliveries are recorded as `Suppressed` instead of sent. The first delivery after the window reopens includes a `suppressedCount` field.

- **Where the counters live:** a database table, one row per destination and window.
- **When they're checked and updated:** the handler reads the counter without locking before the HTTP call. After the call, it increments the counter with an atomic `UPDATE`, in the outbox transaction.
- **Concurrent deliveries can overshoot the limit slightly.** This is a cost guard, not a hard quota, so that's acceptable.
- **Ready for more instances later:** counters in a shared database work with more than one instance, so they don't block scale-out after v1.

Digest mode, which aggregates a window into one summary, is v2.

## 4. Transport and storage configuration

### 4.1 Principles

1. **Use ServiceControl's names and values.** Admins copy the `TransportType` and connection string from the ServiceControl Error instance. Hikyaku understands the same values and the same ServiceControl-specific connection string options ([docs](https://docs.particular.net/servicecontrol/transports)). This also guarantees a matching topology: RabbitMQ routing, the Azure Service Bus topic layout, the SQL subscription table.
2. **Transport settings come from configuration only.** That means environment variables, `appsettings.json`, or a mounted secret file, never the UI or the database. The endpoint can't depend on its own database for startup, and the connection string never reaches a browser. The UI shows the transport type and connection health only.
3. **Hikyaku doesn't create queues or tables in normal operation.** Like ServiceControl containers, it has a **setup mode** (`--setup`). Setup mode creates queues and transport infrastructure, the outbox table and Hikyaku's tables (EF Core migrations), then exits. Normal runs need only send/receive/subscribe rights on the transport and data read/write rights on the database.

### 4.2 Settings

All settings can be supplied as environment variables (`HIKYAKU_` prefix, `_` separators) or in `appsettings.json` (`Hikyaku:` section).

| Setting | Env var | Default | Notes |
| --- | --- | --- | --- |
| `TransportType` | `HIKYAKU_TRANSPORTTYPE` | none (required) | See 4.3 |
| `ConnectionString` | `HIKYAKU_CONNECTIONSTRING` | none (required, except Learning) | Same format as ServiceControl |
| `IncludeLearningTransport` | `HIKYAKU_INCLUDELEARNINGTRANSPORT` | `false` | Must be `true` to use `LearningTransport`, see 4.3 |
| `EndpointName` | `HIKYAKU_ENDPOINTNAME` | `Hikyaku` | Input queue name. Change it to run several Hikyaku instances on one broker |
| `ErrorQueue` | `HIKYAKU_ERRORQUEUE` | `hikyaku.error` | Must not be the ServiceControl error queue; startup fails if it equals `ServiceControlErrorQueue` |
| `ServiceControlErrorQueue` | `HIKYAKU_SERVICECONTROLERRORQUEUE` | `error` | Only used for the check above |
| `ServiceControlInstanceName` | `HIKYAKU_SERVICECONTROLINSTANCENAME` | `Particular.ServiceControl` | Publisher address, for future subscription-based transports |
| `MaximumConcurrencyLevel` | `HIKYAKU_MAXIMUMCONCURRENCYLEVEL` | `4` | |

### 4.3 Supported transports in v1

| `TransportType` | Transport package | Publish/subscribe | Notes |
| --- | --- | --- | --- |
| `LearningTransport` | NServiceBus (built-in) | native | Development only, opt-in. See below |
| `RabbitMQ.QuorumConventionalRouting`, `RabbitMQ.QuorumDirectRouting`, `RabbitMQ.ClassicConventionalRouting`, `RabbitMQ.ClassicDirectRouting` | NServiceBus.RabbitMQ | native | Queue type and routing topology come from the value. Must match ServiceControl's |
| `NetStandardAzureServiceBus` | NServiceBus.Transport.AzureServiceBus | native | See 4.4 |
| `SQLServer` | NServiceBus.Transport.SqlServer | native (subscription table) | `Subscriptions Table` must match ServiceControl's |

#### Learning transport

Hikyaku follows ServiceControl's approach. ServiceControl uses the same `LearningTransport` value, and its installer offers it only when the `ServiceControl_IncludeLearningTransport` environment variable is `true`.

- **Opt-in.** `TransportType=LearningTransport` is accepted only when `IncludeLearningTransport` (`HIKYAKU_INCLUDELEARNINGTRANSPORT`) is `true`. Otherwise startup fails with a message naming the setting. The value is parsed as a boolean after environment-variable expansion, as ServiceControl does. Hikyaku has no installer, so here the setting controls whether the transport can be used at all, not whether an installer lists it. When enabled, startup logs a warning that the transport isn't for production.
- **Connection string = storage directory,** with environment variables expanded (e.g. `%TEMP%\.learningtransport`, `$HOME/.learningtransport`). If it's empty, Hikyaku walks up from the application directory to the first folder containing a `.sln` or `.slnx` file and uses `.learningtransport` there. If there's no such folder, as in a container, startup fails and asks for an explicit path. This matches ServiceControl.
- **`RestrictPayloadSize = false`,** as in ServiceControl.
- **Full local loop:** point Hikyaku, the DevPublisher, and a ServiceControl instance running on the Learning transport (e.g. the Platform Sample) at the same directory. Hikyaku then receives real ServiceControl events without a broker.

In v1 every transport supports publish/subscribe natively, so no publisher registration is needed. `ServiceControlInstanceName` is kept for when subscription-based transports are added.

A `TransportFactory` maps `TransportType` to a configured `TransportDefinition`. Each transport has a `ConnectionStringParser` that removes the ServiceControl-specific options before passing the rest to the transport.

### 4.4 Transport-specific details

#### RabbitMQ

- Supported ServiceControl options: `UseExternalAuthMechanism`, `DisableRemoteCertificateValidation` (logs a warning), `ManagementApiUrl`, `ManagementApiUserName`, `ManagementApiPassword`, `ValidateDeliveryLimits`.
- Exchanges and queues are durable, as ServiceControl requires.
- Setup mode creates the delayed-delivery infrastructure that retries depend on.

#### Azure Service Bus

- The topology must match ServiceControl's:
  - **Topic-per-event (default from ServiceControl 6.4).** Events are published to topics named after the event type, e.g. `servicecontrol.contracts.messagefailed`. Hikyaku subscribes to those topics.
  - **Single topic.** If ServiceControl uses a `TopicName=` option, Hikyaku must use the same value.
  - **Custom topology.** If ServiceControl uses a custom mapping (`ServiceControl_Transport_ASBS_Topology`), the same JSON goes in `HIKYAKU_TRANSPORT_ASBS_TOPOLOGY`.
- Supported ServiceControl options: `TopicName`, `TransportType=AmqpWebSockets`, `EnablePartitioning`, `HierarchyNamespace`.
- **Managed identity**, as in ServiceControl:
  - a bare fully-qualified namespace uses `DefaultAzureCredential`; this also covers certificate auth through the `AZURE_*` environment variables;
  - `Authentication=Managed Identity` (with optional `ClientId=`) uses `ManagedIdentityCredential`.
- The transport's name-shortening rules must not be overridden, or the subscription won't match ServiceControl's entities.
- Least privilege: Hikyaku needs to receive on its own queue and send to it. Setup mode additionally needs rights to manage entities.

#### SQL Server

- Supported ServiceControl options: `Queue Schema` (applies to Hikyaku's own queues), `Subscriptions Table=<table>[@schema[@catalog]]`.
- Setup mode creates the input queue, error queue and delayed-delivery table.
- Least privilege at runtime: read and write on Hikyaku's own queue tables, and read and write on the subscription table. No rights on ServiceControl's tables: ServiceControl writes the events into Hikyaku's input table.
- The storage database (4.7) can be the transport database. The transport still runs in `ReceiveOnly` mode with the outbox, as on the other transports, so there is one code path.

### 4.5 Endpoint configuration

```csharp
endpointConfiguration.UseSerialization<SystemJsonSerializer>();
endpointConfiguration.Conventions().DefiningEventsAs(t =>
    typeof(IEvent).IsAssignableFrom(t) ||
    (t.Namespace?.StartsWith("ServiceControl.Contracts") ?? false));
endpointConfiguration.SendFailedMessagesTo(settings.ErrorQueue);
// no auditing: processing these events should not show up in ServiceControl audit data
endpointConfiguration.Recoverability().CustomPolicy(DeliveryRecoverabilityPolicy.Invoke);

transport.TransportTransactionMode = TransportTransactionMode.ReceiveOnly; // required by the outbox

var persistence = endpointConfiguration.UsePersistence<SqlPersistence>();
var dialect = persistence.SqlDialect<SqlDialect.MsSqlServer>(); // or SqlDialect.PostgreSql, from StorageType
dialect.Schema(settings.Database.Schema); // see 4.7
persistence.ConnectionBuilder(() => storage.CreateConnection());

var outbox = endpointConfiguration.EnableOutbox();
outbox.KeepDeduplicationDataFor(settings.Outbox.DeduplicationWindow);

if (setupMode) endpointConfiguration.EnableInstallers();
```

Handlers get an EF Core `HikyakuDbContext` bound to the outbox's connection and transaction. They take them from `context.SynchronizedStorageSession.SqlPersistenceSession()` and call `Database.UseTransaction(...)`, following the [SQL Persistence and EF Core sample](https://docs.particular.net/samples/entity-framework-core/). They never call `SaveChanges` with their own transaction.

The API's configuration writes (destinations, rules, audit log) don't involve messaging. They use ordinary EF Core transactions on their own connections.

### 4.6 Decommissioning

`hikyaku --unsubscribe` unsubscribes from every contract event and exits. On native publish/subscribe transports, this removes the subscriptions and bindings, so events stop piling up in a queue nobody reads.

### 4.7 Storage

The outbox needs an NServiceBus persistence. SQL Persistence doesn't support SQLite, so Hikyaku uses SQL Server or PostgreSQL. These are the same engines, with the same setting names, as ServiceControl 7 storage. A team running ServiceControl with SQL storage already operates one of them.

| Setting | Env var | Default | Notes |
| --- | --- | --- | --- |
| `StorageType` | `HIKYAKU_STORAGETYPE` | none (required) | `SQLServer` or `PostgreSQL` |
| `Database.ConnectionString` | `HIKYAKU_DATABASE_CONNECTIONSTRING` | none (required) | The database must exist |
| `Database.Schema` | `HIKYAKU_DATABASE_SCHEMA` | `hikyaku` | Holds both the outbox and Hikyaku's tables. Setup mode creates it if missing |
| `Database.CommandTimeout` | `HIKYAKU_DATABASE_COMMANDTIMEOUT` | `30` | Seconds |
| `Outbox.DeduplicationWindow` | `HIKYAKU_OUTBOX_DEDUPLICATIONWINDOW` | `7.00:00:00` | How long processed message IDs are remembered. Only protects against transport redeliveries, which happen within minutes |
| `SubjectState.Retention` | `HIKYAKU_SUBJECTSTATE_RETENTION` | `45.00:00:00` | Failed-message rows only, see 3.3 |
| `DeliveryLog.Retention` | `HIKYAKU_DELIVERYLOG_RETENTION` | `30.00:00:00` | |
| `AuditLog.Retention` | `HIKYAKU_AUDITLOG_RETENTION` | `365.00:00:00` | |

Notes:

- **Sharing a database is fine, sharing a schema isn't.** Hikyaku can use the same database server, or the same database, as ServiceControl or the SQL Server transport. Keep the `hikyaku` schema separate so permissions and backups can be scoped.
- **Passwordless authentication:**
  - SQL Server: use `Authentication=Active Directory Managed Identity` (or another Microsoft Entra mode supported by `Microsoft.Data.SqlClient`) in the connection string.
  - PostgreSQL: token authentication (Microsoft Entra ID, AWS RDS IAM) is v2.
- **Cleanup:** SQL Persistence removes expired outbox rows by itself. A hosted service removes expired subject-state, delivery log, audit log and rate-limit rows every hour.
- **Local development:** use the Learning transport (with `HIKYAKU_INCLUDELEARNINGTRANSPORT=true`) plus a PostgreSQL container. The repository provides a `docker-compose.dev.yml`.

## 5. Security

### 5.1 Threat model, briefly

| Asset | Threat | Mitigation |
| --- | --- | --- |
| Webhook URLs (Zapier catch hooks are bearer capabilities) | Leak via UI, logs, backups | Encrypted at rest, write-only in API, redacted in logs (5.4) |
| Transport and database credentials | Leak via UI or DB | Configuration only, never stored or exposed (4.1) |
| Internal network | SSRF through admin-configured URLs | Outbound guard (5.5) |
| Failed-message content (personal data) | Exfiltration to third parties | Bodies and headers never forwarded; exception text opt-in (5.6) |
| Configuration | Unauthorized change | OIDC + roles + audit log (5.2, 5.3, 5.7) |
| Downstream budget | Notification storm | Rate limits (3.5) |

### 5.2 Authentication: reuse the ServiceControl OIDC setup

From 6.11, ServiceControl supports OIDC: it validates JWTs against `Authentication.Authority` and `Authentication.Audience`. It also publishes the SPA settings (`authority`, `client_id`, `api_scopes`, `audience`, `scopes`) at the **anonymous** endpoint `GET {primary}/api/authentication/configuration`. ServicePulse configures itself from that endpoint ([docs](https://docs.particular.net/servicecontrol/security/)).

Hikyaku supports two modes:

#### Mode A: `ServiceControl` (default)

- At startup, the backend fetches `{Hikyaku:ServiceControl:Url}/api/authentication/configuration` and uses:
  - `authority` + `audience` to validate incoming JWTs;
  - `client_id`, `scopes` / `api_scopes`, `authority` to answer the SPA's own `GET /api/auth/configuration`, the same shape ServiceControl returns.
- The SPA signs in as the **ServicePulse client**, so admins only add Hikyaku's URLs to the existing ServicePulse app registration:
  - Redirect URI: `https://hikyaku.example.com/`
  - Post-logout redirect URI: `https://hikyaku.example.com/`
  - Silent renew URI: `https://hikyaku.example.com/silent-renew.html`
- Tokens are issued for the ServiceControl API audience. One sign-in works for both tools, and the same IdP users and roles apply.
- Safety rules for discovery:
  - The ServiceControl URL must be HTTPS. Plain HTTP is allowed only when `Authentication.RequireHttpsMetadata=false`, which logs a warning.
  - Discovery runs **once at startup**. Nothing changes at runtime. If the fetch fails, startup fails: Hikyaku never falls back to running without auth.
  - If ServiceControl reports `enabled: false`, Hikyaku refuses to start unless `Authentication.Enabled=false` is set explicitly in Hikyaku (development).
  - Any discovered value can be overridden or pinned in Hikyaku's own settings. Pinning `Authority` is recommended in production, so a tampered or misconfigured discovery endpoint can't change which issuer is trusted.

**Trade-off of mode A.** A token obtained in Hikyaku is valid against ServiceControl, and the reverse. In practice it's the same people with the same roles, but the scope of a stolen token is wider. Mode B avoids this.

#### Mode B: `Explicit`

Hikyaku has its own app registrations (an API audience such as `api://hikyaku`, plus a SPA client) in the same or a different IdP. The setting names are the same as ServiceControl's:

| Setting | Env var |
| --- | --- |
| `Authentication.Enabled` | `HIKYAKU_AUTHENTICATION_ENABLED` |
| `Authentication.Source` (`ServiceControl` / `Explicit`) | `HIKYAKU_AUTHENTICATION_SOURCE` |
| `ServiceControl.Url` | `HIKYAKU_SERVICECONTROL_URL` |
| `Authentication.Authority` | `HIKYAKU_AUTHENTICATION_AUTHORITY` |
| `Authentication.Audience` | `HIKYAKU_AUTHENTICATION_AUDIENCE` |
| `Authentication.RequireHttpsMetadata` | `HIKYAKU_AUTHENTICATION_REQUIREHTTPSMETADATA` |
| `Authentication.Spa.ClientId` | `HIKYAKU_AUTHENTICATION_SPA_CLIENTID` |
| `Authentication.Spa.Authority` | `HIKYAKU_AUTHENTICATION_SPA_AUTHORITY` |
| `Authentication.Spa.ApiScopes` (JSON array) | `HIKYAKU_AUTHENTICATION_SPA_APISCOPES` |
| `Authentication.Spa.OfflineAccessScopeEnabled` | `HIKYAKU_AUTHENTICATION_SPA_OFFLINEACCESSSCOPEENABLED` |
| `Authentication.RoleBasedAuthorizationEnabled` | `HIKYAKU_AUTHENTICATION_ROLEBASEDAUTHORIZATIONENABLED` |
| `Authentication.RolesClaim` | `HIKYAKU_AUTHENTICATION_ROLESCLAIM` |
| `Authentication.SubjectIdClaim` | `HIKYAKU_AUTHENTICATION_SUBJECTIDCLAIM` |
| `Authentication.SubjectNameClaim` | `HIKYAKU_AUTHENTICATION_SUBJECTNAMECLAIM` |

In mode A only `ServiceControl.Url` is required. The role and subject claim settings must be set in both modes, because ServiceControl's discovery endpoint doesn't return them. They should mirror the ServiceControl instance's values.

#### SPA token handling

Same as ServicePulse:

- Authorization Code + PKCE (`oidc-client-ts`).
- Tokens in `sessionStorage`.
- Refresh-token renewal when `offline_access` is allowed, iframe fallback otherwise.
- The API accepts bearer tokens only, with no cookies, so CSRF protection isn't needed for API calls.

### 5.3 Authorization: reuse the ServiceControl roles

Hikyaku uses ServiceControl's three role names ([docs](https://docs.particular.net/servicecontrol/security/configuration/authorization)). ServiceControl already says only `admin` manages notifications, so Hikyaku follows that:

| Role | Hikyaku permissions |
| --- | --- |
| `reader` | View status, destinations (secrets masked), rules, delivery log |
| `writer` | `reader` + send a test notification to an existing destination |
| `admin` | Everything: create, edit and delete destinations and rules; view the config audit log |

- With `RoleBasedAuthorizationEnabled=false` (the default, as in ServiceControl), every authenticated user is `admin`. A startup warning recommends enabling it.
- The roles claim can be a flat name or a dotted path (`realm_access.roles`), and can be a string or an array, as in ServiceControl.
- Requests without the subject ID and name claims are rejected when RBAC is on, because the audit log needs both.

### 5.4 Secrets at rest

- Destination secrets (webhook URL, HMAC signing key) are encrypted with ASP.NET Core Data Protection before they're written to the database.
- The key ring is kept **outside the database**, so a leaked database dump or backup doesn't contain the keys that decrypt it.
  - Default: a mounted volume (`/keys`).
  - Production: Azure Key Vault (`Hikyaku:DataProtection:*` settings), or a mounted directory with stricter permissions.
  - Storing the key ring in the database (the EF Core key store) is deliberately not offered.
- The API never returns a secret. Responses include a masked form (`https://hooks.zapier.com/hooks/catch/****/****/`) and a `hasSecret` flag. Updating a destination without a new secret keeps the existing one.
- Webhook URLs, tokens and connection strings never appear in logs, traces or exception messages. A redaction pass runs on `HttpRequestException` messages, and outbound HTTP logging is off.
- Database backups contain ciphertext. Without the key ring the secrets can't be recovered, which is intentional. The key ring must be backed up separately.

### 5.5 Outbound requests (SSRF guard)

Admins can enter any URL and the server calls it from inside the network, so all deliveries go through one hardened `HttpClient`:

- **HTTPS only.** Plain HTTP is allowed only when `Hikyaku:Outbound:AllowHttp=true`, for development.
- **IP filtering at connect time.** A `SocketsHttpHandler.ConnectCallback` resolves the host and rejects loopback, private (RFC 1918, RFC 4193), link-local (including `169.254.169.254` cloud metadata), CGNAT, multicast and unspecified addresses. Filtering when connecting, not when validating the URL, also defeats DNS rebinding.
- **Exceptions** go through an explicit `Hikyaku:Outbound:AllowedNetworks` list (CIDR), for on-prem webhook receivers.
- **No redirects** (`AllowAutoRedirect=false`). A 3xx is recorded as `Rejected`.
- **Timeouts and size limits:** 10s request timeout, 64 KB cap on the response body read, and the body is never stored.
- **Proxy:** none unless configured.
- **Zapier preset:** the host must be `hooks.zapier.com`, so a typo can't send data elsewhere.

### 5.6 Data minimization

- Message bodies and headers are **never** forwarded in v1.
- Exception messages (`MessageFailed`) and failure reasons (`CustomCheckFailed`) are free text that can contain business data. They're forwarded only when the destination has *Include exception/failure text* on (default **off**). Exception **type**, endpoint, message type, host and timestamps are always included.
- The delivery log stores metadata only: notification ID, event type, destination, attempt, outcome, HTTP status, duration, and a short error category. It stores no payload and no response body. Retention is configurable (default 30 days).

### 5.7 Config audit log

Every create, update or delete of a destination or rule is recorded: subject ID, subject name, timestamp, action, entity, and the changed field names (secret values are never recorded). The log is visible to `admin`, written to the `Hikyaku.Audit` log category as structured JSON, and kept 1 year by default.

### 5.8 HTTP hardening

- **TLS:** Kestrel HTTPS with a certificate, or a reverse proxy. Forwarded-headers settings mirror ServiceControl's (`ForwardedHeaders.Enabled`, `TrustAllProxies`, `KnownProxies`, `KnownNetworks`); production docs recommend `TrustAllProxies=false`.
- **Headers:** strict CSP (`default-src 'self'`, plus `connect-src` for the IdP), `X-Content-Type-Options`, `Referrer-Policy: no-referrer`, `frame-ancestors 'none'`, and HSTS when HTTPS is on.
- **Anonymous endpoints:** only `/health`, `/health/ready`, `/api/auth/configuration` and the SPA static files.

### 5.9 Outbound authenticity

Generic webhooks can have an HMAC-SHA256 signing secret. Each request then carries:

- `X-Hikyaku-Timestamp`: Unix seconds.
- `X-Hikyaku-Signature`: `v1=<hex(HMAC(secret, timestamp + "." + body))>`.
- `Idempotency-Key`: the `NotificationId`.

Receivers can verify where a request came from and reject replays. Zapier catch hooks don't verify signatures, so their protection is that the URL is secret.

## 6. Destinations, rules and payload

### 6.1 Destinations (v1)

| Type | Config | Notes |
| --- | --- | --- |
| `Zapier` | Catch hook URL (secret) | Host locked to `hooks.zapier.com` |
| `Webhook` | URL (secret), optional HMAC secret, optional static headers (secret values) | Generic JSON POST |

Common fields: name, enabled, include exception text, rate limit (count and window).

### 6.2 Rules

A rule links a destination to a filter:

- **Event types:** a multi-select from the table in section 2.
- **Endpoint name:** optional; exact match or glob (`Sales.*`).
- **Minimum severity:** optional.

An event goes to each destination that has at least one matching enabled rule, and **at most once per destination**, even when several rules match. The event handler caches rules in memory and invalidates the cache when the API changes them.

### 6.3 Payload (schema v1)

Zapier works best with flat JSON, so the payload is flat. Fields that don't apply are omitted, not null.

```json
{
  "schemaVersion": 1,
  "notificationId": "0b7e…",
  "eventType": "MessageFailed",
  "severity": "error",
  "occurredAt": "2026-12-03T09:41:12Z",
  "title": "Sales.PlaceOrder failed in Sales.Endpoint",
  "endpointName": "Sales.Endpoint",
  "host": "sales-01",
  "messageType": "Sales.PlaceOrder",
  "failedMessageId": "8b9c…",
  "exceptionType": "System.TimeoutException",
  "exceptionMessage": "only if the destination opts in",
  "servicePulseUrl": "https://servicepulse.example.com/…",
  "suppressedCount": 0,
  "source": "hikyaku"
}
```

The schema is versioned. Breaking changes bump `schemaVersion`, and each destination stays pinned to the version it was created with until an admin changes it.

### 6.4 ServicePulse links

When `ServicePulseUrl` (`HIKYAKU_SERVICEPULSEURL`) is set, every notification carries a `servicePulseUrl` pointing to the most relevant ServicePulse page. Without the setting, the field is omitted.

**Only ServicePulse 2.x and later is supported.** The routes below are identical in every 2.x release checked (2.0.0 to 2.9.0, plus `master`). They come from `src/Frontend/src/router/routeLinks.ts` in the ServicePulse repository. ServicePulse uses hash-based routing, so every link has the form `{ServicePulseUrl}/#/{route}`.

| Event | Route |
| --- | --- |
| `MessageFailed`, `MessageFailureResolvedByRetry`, `MessageFailureResolvedManually`, `MessageEditedAndRetried` | `#/messages/{FailedMessageId}` |
| `HeartbeatStopped`, `HeartbeatRestored` | `#/heartbeats/instances/{EndpointName}` (URL-encoded) |
| `CustomCheckFailed`, `CustomCheckSucceeded` | `#/custom-checks` |
| `FailedMessagesArchived` | `#/failed-messages/all-deleted-messages` |
| `FailedMessagesUnArchived` | `#/failed-messages/all-failed-messages` |

Notes:

- **Message link.** `#/messages/{id}` is the canonical message route in 2.x. The older-looking `#/failed-messages/message/{id}` still exists in 2.x, but only as a redirect to it.
- **Integrated ServicePulse.** For ServicePulse hosted inside ServiceControl (6.13+), `ServicePulseUrl` is the ServiceControl instance's own URL.
- **Keeping it in one place.** The route table lives in a single `ServicePulseLinks` class with unit tests, so it's easy to update if a future ServicePulse major changes the routes.

## 7. API (v1)

All under `/api`, JSON, bearer auth unless noted.

| Method & path | Role | Purpose |
| --- | --- | --- |
| `GET /auth/configuration` | anonymous | SPA OIDC settings |
| `GET /status` | reader | Transport type, endpoint name, last event received per type, setup hints |
| `GET /destinations`, `GET /destinations/{id}` | reader | Secrets masked |
| `POST /destinations`, `PUT /destinations/{id}`, `DELETE /destinations/{id}` | admin | |
| `POST /destinations/{id}/test` | writer | Sends a sample notification marked `"test": true` |
| `GET /rules`, `POST /rules`, `PUT /rules/{id}`, `DELETE /rules/{id}` | reader / admin | |
| `GET /deliveries?destination=&outcome=&eventType=&from=&to=` | reader | Paged delivery log |
| `GET /audit-log` | admin | Config changes |

Health: `GET /health` (liveness), `GET /health/ready` (endpoint started, database reachable).

The status page warns if no event has been received for a configurable period. The most common cause is `EnableExternalIntegrationsPublishing` being off in ServiceControl. Hikyaku can't query that setting, so the page shows it as a checklist item.

## 8. UI (SPA)

- **Stack:** Vue 3 + TypeScript + Vite, the same stack as ServicePulse, so it's familiar to the people who'd maintain both.
- **Packaging:** built into `wwwroot` of the host at publish time and served by ASP.NET Core with a fallback to `index.html`.
- **Pages:**
  - **Status:** transport, last events, setup checklist.
  - **Destinations:** list, create/edit with write-only secret fields, test button.
  - **Rules.**
  - **Deliveries:** filterable log.
  - **Audit log:** admin only.
- The UI hides actions the user's role can't perform. The API enforces the same rules independently.

## 9. Deployment

- **Container image:** `hikyaku`, non-root user, port 8080, volume `/keys` (Data Protection key ring). Storage is an external SQL Server or PostgreSQL database (4.7).
- **Commands:**
  - default: run.
  - `--setup`: create queues and transport infrastructure, the schema, the outbox table and Hikyaku's tables, then exit. This is the only mode that needs rights to create queues or change the schema.
  - `--unsubscribe`: decommission, then exit.
- **Single instance in v1.** The outbox and rate-limit counters would already work with several instances, since they live in the shared database. The rule cache would not: it's invalidated in-process when the API changes rules, so the other instances wouldn't see the change. Scale-out is v2 and needs cache invalidation across instances, e.g. a version row checked periodically.
- **Observability:** OpenTelemetry traces and metrics (NServiceBus instrumentation plus `hikyaku.deliveries` counters by outcome and destination type). Logs go to stdout as JSON.

### Example: alongside a ServiceControl container on RabbitMQ

```yaml
services:
  hikyaku:
    image: hikyaku:latest
    environment:
      HIKYAKU_TRANSPORTTYPE: RabbitMQ.QuorumConventionalRouting
      HIKYAKU_CONNECTIONSTRING: host=rabbitmq;username=hikyaku;password=${HIKYAKU_RABBIT_PASSWORD}
      HIKYAKU_STORAGETYPE: PostgreSQL
      HIKYAKU_DATABASE_CONNECTIONSTRING: Host=postgres;Database=hikyaku;Username=hikyaku;Password=${HIKYAKU_DB_PASSWORD}
      HIKYAKU_SERVICECONTROL_URL: https://servicecontrol.example.com:33333
      HIKYAKU_AUTHENTICATION_ROLEBASEDAUTHORIZATIONENABLED: "true"
      HIKYAKU_SERVICEPULSEURL: https://servicepulse.example.com
    volumes:
      - hikyaku-keys:/keys
```

Run the same image once with `--setup` before the first start and after each upgrade, using credentials that can create queues and change the schema. Normal runs use the restricted credentials shown above.

## 10. Solution layout

```text
src/
  Hikyaku/                    ASP.NET Core host: API, NServiceBus endpoint, SPA hosting, CLI modes
  Hikyaku.Transports/         TransportFactory, ServiceControl connection-string parsers
  Hikyaku.Delivery/           Notification model, payload rendering, SSRF-guarded HttpClient, recoverability policy
  Hikyaku.Storage/            EF Core context bound to the SQL Persistence session, migrations for SQL Server and PostgreSQL
  ui/                         Vue 3 + TypeScript SPA
tools/
  Hikyaku.DevPublisher/       Publishes sample ServiceControl.Contracts events on the Learning transport
tests/
  Hikyaku.Tests/              Unit tests (parsers, keys, rules, SSRF guard, policy)
  Hikyaku.AcceptanceTests/    Learning transport + PostgreSQL/SQL Server containers + DevPublisher + stub webhook receiver
docs/
  design.md
docker-compose.dev.yml        PostgreSQL for local development
```

Target: .NET 10 (LTS), the current NServiceBus major supporting it, and the latest `ServiceControl.Contracts`.

## 11. Milestones

1. **Skeleton:** host and settings, Learning transport, SQL Persistence with outbox on PostgreSQL, all event handlers logging, DevPublisher, `--setup`.
2. **Delivery:** notification model, subject state and duplicate rules (3.3), fan-out, webhook and Zapier delivery, SSRF guard, recoverability, delivery log. Acceptance tests cover the cases in 3.3: the same event re-sent with a new message ID gives one delivery; fail, resolve, fail, resolve gives two "resolved" deliveries; a stale `MessageFailed` after a resolve gives none. Then SQL Server storage.
3. **Configuration API:** destinations and rules CRUD, secrets encryption, audit log.
4. **Auth:** OIDC both modes, RBAC, `/api/auth/configuration`.
5. **UI:** SPA pages.
6. **Transports:** RabbitMQ, Azure Service Bus, SQL Server, with tests against real brokers in containers (Azure Service Bus through the emulator).
7. **Packaging:** container image, docs, compose examples.

## 12. Open questions

1. **Mode A client reuse.** Some IdPs limit redirect URIs per client, or reject a second origin for a SPA client. If that's common, should mode B be the default?
