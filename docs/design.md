# Hikyaku: design

Status: draft, v1 scope
Last updated: 2026-12-05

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
- Slack/Teams/email destinations, payload templating.
- Digests and other rule types beyond the filters in 6.2. They're being discussed separately (section 12).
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

Hikyaku adds two events of its own, for the outage ServiceControl can't report (3.7):

| Event | Raised when | Severity in Hikyaku |
| --- | --- | --- |
| `ServiceControlUnreachable` | ServiceControl hasn't answered Hikyaku's health check for `Health.ServiceControlUnreachableAfter` | error |
| `ServiceControlRestored` | ServiceControl answers again after `ServiceControlUnreachable` | resolved |

Facts that shape the design:

- **Publishing is off by default from ServiceControl 7.** `ServiceControl/EnableExternalIntegrationsPublishing` must be `true` on the Error instance and on every ingestion-only worker. A worker without it silently publishes nothing for the failures it ingests.
- **Events are JSON and don't implement `IEvent`.** The subscriber must use `SystemJsonSerializer` and a convention that treats the `ServiceControl.Contracts` namespace as events.
- **Events are sent in batches, and duplicates are expected.** ServiceControl stores a dispatch request per event, then a background loop publishes them in batches and deletes the requests afterwards. If the process stops partway through a batch, or the delete fails, the whole batch is published again. Every publish gets a **new NServiceBus message ID**, so subscribers can't detect re-sends by message ID (section 3.3).
- **Some events can be lost.** If a single `Publish` call fails, ServiceControl logs "Failed dispatching external integration event", raises an `ExternalIntegrationEventFailedToBePublished` event (visible in ServicePulse), and drops that event without retrying. Hikyaku can't detect this.
- **`MessageFailed` is rebuilt when it's published.** The dispatch request holds only the failed message ID. The event is built from the failed message's **latest** processing attempt at publish time, so a re-send can show a newer failure than the original. All other events are built from data stored with the request.
- **Bulk operations in ServicePulse produce one event per message.** Marking pending retries as resolved publishes one `MessageFailureResolvedManually` per message. Retrying a group publishes one `MessageFailureResolvedByRetry` per message that succeeds, and one new `MessageFailed` per message that fails again. Only archiving and unarchiving are batched, as one event with a list of IDs. A single click can produce thousands of events, so rate limiting (3.5) is the v1 guard and the rules discussion (section 12) has to account for it.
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
- **Rate-limit saga**: one instance per rate-limited destination. It decides when each delivery may go out, or whether it's suppressed (3.5). Destinations without a limit skip it.
- **Delivery handler**: performs a single HTTP delivery, with NServiceBus recoverability providing retries and backoff.
- **API + SPA**: an HTTP API protected by JWT bearer tokens, plus the SPA's static files served by the same host. One origin means no CORS configuration.

Storage is SQL Server or PostgreSQL (section 4.7). One database holds:

- the NServiceBus outbox and the rate-limit saga's data, managed by SQL Persistence;
- Hikyaku's own tables, managed by EF Core: destinations, rules, subject state (3.3), the delivery log, error-queue entries (3.6) and the config audit log.

All handlers, including the saga, run with the outbox enabled. Each handler's EF Core writes and its outgoing messages commit in one database transaction.

### 3.1 Event flow

```mermaid
sequenceDiagram
    participant SC as ServiceControl
    participant H as Event handler
    participant DB as Database
    participant Q as Hikyaku queue
    participant S as Rate-limit saga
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
        H->>Q: SendLocal one message per destination:<br/>ForwardNotification, or RequestDelivery if rate-limited
    end
    Note over H,Q: outbox commits the writes and the outgoing messages<br/>in one transaction, then dispatches
    opt destination is rate-limited (3.5)
        Q->>S: RequestDelivery
        S->>S: take a token from the bucket (row locked)
        alt token available
            S->>Q: ForwardNotification now
        else Throttle mode, within MaxDelay
            S->>Q: ForwardNotification, delayed to its slot
        else otherwise
            S->>DB: delivery log "Suppressed"
        end
    end
    Q->>D: ForwardNotification
    Note over D,DB: outbox: already processed this message ID? skip
    D->>Z: POST JSON (SSRF-guarded HttpClient)
    alt 2xx
        D->>DB: delivery log "Delivered"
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
  ServiceControlUrl Uri?    (ServiceControlUnreachable and ServiceControlRestored)
  MessageCount     int?      (archive and unarchive events)
```

The ServicePulse link (6.4) isn't part of the record. It's computed when the payload is rendered, so a change to `ServicePulseUrl` applies to deliveries still in flight.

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
| Failed message | `FailedMessageId` | `Generation`: `TimeOfFailure` of the latest `MessageFailed` seen; `LastEventType`; `EndpointName` and `MessageType` from that `MessageFailed` |
| Endpoint instance | `EndpointName` + `HostId` | `LastEventType` (stopped or restored), `LastEventAt` |
| Custom check | `CustomCheckId` + `HostId` | `LastEventType` (failed or succeeded), `LastEventAt` |

Rules, applied before fan-out:

| Event | Notify when | Otherwise |
| --- | --- | --- |
| `MessageFailed` | `TimeOfFailure` is newer than the stored `Generation`, or there's no row. Set `Generation = TimeOfFailure`, `LastEventType = MessageFailed`, and the processing endpoint and message type | Duplicate or stale: skip |
| `MessageFailureResolvedByRetry`, `MessageFailureResolvedManually`, `MessageEditedAndRetried` | `LastEventType` differs from this event, or there's no row. Set `LastEventType` | Same event within the same failure generation: skip |
| `FailedMessagesArchived`, `FailedMessagesUnArchived` | The rule above holds for **at least one** of the listed IDs. Update every listed ID. Notify once per endpoint the changed messages failed in, with `EndpointName` and `MessageCount`, the number of its IDs that changed; IDs whose failure predates Hikyaku make one notification without an endpoint | No ID changed: skip |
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
- **Deliveries that end in `hikyaku.error` leave no outbox record,** because their transaction never committed. That's correct: a later redelivery of one of them is a new attempt. They're recorded separately and shown on the health page (3.6).

#### What the outbox can't cover

The HTTP call isn't part of the database transaction. If the process crashes after the destination returns 2xx but before the outbox commits, the message is retried and the destination is called again. Generic webhooks receive the `NotificationId` in an `Idempotency-Key` header, which stays the same across retries, so receivers can dedupe themselves. Zapier has no such mechanism, so a rare duplicate Zap run is possible.

#### Keeping the transaction short

The outbox opens its transaction before the handler runs, and it stays open during the HTTP call (up to the 10s timeout). To avoid holding locks during that time, the delivery handler makes **no writes before the HTTP call**. It only reads, at read-committed isolation, and writes the delivery log afterwards. Rate limiting happens before the delivery handler, in the saga (3.5), so it adds nothing to this transaction.

### 3.4 Retries and failure classification

The delivery handler uses a custom recoverability policy:

| Outcome | Action |
| --- | --- |
| 2xx | Success |
| 408, 429, 5xx, timeout, connection error | Delayed retry. Honour `Retry-After` when present; default schedule 10s, 1m, 5m, 15m, 1h |
| Other 4xx | Permanent: recorded as `Rejected`, message completed, no retry |
| SSRF guard refusal, invalid configuration | Permanent: recorded as `Blocked`, message completed |
| Destination deleted or disabled since the delivery was scheduled | Recorded as `Skipped`, message completed |
| Retries exhausted | Message moves to `hikyaku.error`, recorded as `Exhausted` |

- **`Delivered`, `Rejected` and `Blocked`** are written inside the handler, so they commit with the outbox record.
- **A retry rolls back everything,** so failed attempts leave nothing in the delivery log. Each retry is logged and counted in metrics instead.
- **`Exhausted`** is written in its own transaction by a `MessageSentToErrorQueue` notification, because the handler's transaction has rolled back by then.

`hikyaku.error` is deliberately **not** ServiceControl's error queue (see section 2 and the guard in 4.2). Exhausted deliveries are listed in the UI (3.6). Replaying them is out of scope for v1 (section 1).

### 3.5 Rate limiting and throttling

Each destination has an optional limit: at most N deliveries per window, e.g. 20 per 10 minutes. What happens over the limit depends on the destination's **limit mode**:

| Mode | Over the limit | Use it when |
| --- | --- | --- |
| `Suppress` (default for Zapier) | The delivery is recorded as `Suppressed` and not sent. The next delivery that goes out includes a `suppressedCount` field. | Cost matters more than completeness, e.g. Zapier tasks billed per run |
| `Throttle` (default for webhooks) | The delivery is deferred and sent when the limit allows. Nothing is dropped unless the backlog exceeds `MaxDelay`. | Every notification matters, or the receiver enforces its own rate limit |

Throttling works like consumer-side throttling on Azure Service Bus or SQS, but per destination instead of per queue.

#### The rate-limit saga

Each rate-limited destination has a `DestinationRateLimitSaga`, correlated by `DestinationId`. For such a destination, the event handler sends a `RequestDelivery` to the saga instead of a `ForwardNotification`. The message carries the notification and the destination's limit settings, so the saga doesn't read configuration.

The saga keeps a **token bucket**: capacity N, refilled at N per window, which allows a burst of N and then an even rate. Its data is two numbers and a counter: tokens, last update time, and suppressed count. For each request it:

1. Refills the bucket for the time elapsed since the last update.
2. **Token available:** takes it and sends the `ForwardNotification` immediately.
3. **No token, `Throttle` mode:** the request takes the next free slot. Tokens can go negative: the deficit is the backlog, and the slot is `(1 - tokens) × window / N` from now. If the slot is within `MaxDelay` (default 24 hours), the saga takes the token and sends the `ForwardNotification` with `DelayDeliveryWith` until the slot, and the delivery log records `Throttled` with the scheduled time. Otherwise the delivery is suppressed, so a runaway storm can't grow the backlog forever.
4. **No token, `Suppress` mode:** the delivery is recorded as `Suppressed`.
5. Suppressed deliveries increment the suppressed count. The next delivery the saga sends carries it as `suppressedCount`, and the count resets. Deliveries that follow no suppression don't have the field.

Why a saga instead of counters checked by the delivery handler:

- **The limit is exact.** SQL Persistence locks the saga row while the handler runs, so requests for one destination are evaluated one at a time. Counters read without a lock let concurrent deliveries overshoot.
- **Each delivery is scheduled once.** The saga assigns every throttled delivery its own slot, spaced `window / N` apart, in arrival order. There's no re-checking on arrival, no jitter, and no herd of deferred messages waking at the start of a window.
- **The delivery handler stays simple.** It makes no rate-limit reads or writes, and its transaction only covers the HTTP call and the delivery log (3.3).
- **The backlog is known.** The token deficit tells how many deliveries are waiting, and the `Throttled` entries tell until when.
- **It's the natural home for digests** if the rules discussion adds them (section 12): a per-destination saga with a timeout per window.

Details:

- **The saga never calls a destination.** Its transaction is a few milliseconds long, so holding the row lock is cheap. A bulk action in ServicePulse that produces thousands of events for one destination is processed one request at a time for that destination, which is the point. Other destinations aren't affected.
- **Idle sagas complete.** After each request, the saga makes sure an idle-check timeout is pending for when the bucket will be full again. When it fires and the bucket is full, the saga completes and its row is deleted; otherwise it waits for the next one. A full bucket is the same state as a new saga, so nothing is lost. The exception is a suppressed count that no delivery has carried yet: the saga keeps it until the next delivery. No cleanup job is needed.
- **Limit changes** take effect with the next request: each request carries the destination's current limit, and the bucket is capped at the new count.
- **Disabled or deleted destinations.** A delivery scheduled before the change still arrives. The delivery handler already loads the destination to decrypt its URL. If it's gone or disabled, the delivery is recorded as `Skipped` and not sent.
- **Ordering:** slots follow arrival order, but delayed delivery doesn't guarantee exact order. Each payload carries `occurredAt`, so receivers can sort.
- **Receiver-side limits:** a `429` with `Retry-After` is honoured as a delayed retry (3.4) in both modes. Throttling avoids reaching that point. A retry doesn't take another token.
- **Transport support:** every v1 transport supports delayed delivery. On RabbitMQ it needs the delayed-delivery infrastructure that setup mode creates (4.4). SQL Persistence stores saga data in the same database and schema as the outbox (4.7). Setup mode creates the saga table.
- **Scale-out:** the saga's data and lock are in the shared database, so the limit holds with more than one instance.

Digests, which aggregate a window into one summary, are part of the rules discussion (section 12).

### 3.6 Messages in `hikyaku.error`

Anything that ends in `hikyaku.error` must be visible without access to the broker. Two kinds of messages can end up there:

- **Deliveries** (`ForwardNotification`) that exhausted their retries.
- **ServiceControl events** whose handler failed every retry, e.g. because the database was unreachable for a long time. No notification was created for them, so no delivery record exists.

A `MessageSentToErrorQueue` recoverability notification records both kinds in an `ErrorQueueEntry` table, in its own transaction:

- message ID, kind (`delivery` or `event`), message type, time moved;
- for deliveries: destination, `NotificationId`, and the delivery is marked `Exhausted` in the delivery log;
- for events: the ServiceControl event type and subject (failed message ID, endpoint, or custom check);
- exception type and message, passed through the same redaction as logs (5.4).

The entries are shown on the health page (7.1). While any entry is unacknowledged, the health status is `Degraded`. A `writer` or `admin` can acknowledge entries after dealing with them. Acknowledging hides an entry; it doesn't touch the queue. Acknowledged entries are removed after `DeliveryLog.Retention` (4.7).

If recording the entry fails too, e.g. because the database is down, the failure is logged at error level and counted in the `hikyaku.error_queue.unrecorded` metric. The health page then already shows the database as unhealthy.

### 3.7 ServiceControl not answering

When ServiceControl is down, it publishes nothing, so no rule can tell anyone, and its own custom checks can't either. Hikyaku notices instead: its health check (7.1) calls `ServiceControl.Url` every 30 seconds, and it raises two events of its own (section 2), delivered through the same rules, rate limits and delivery log as ServiceControl's:

- **`ServiceControlUnreachable`**, once ServiceControl hasn't answered for `Health.ServiceControlUnreachableAfter` (5 minutes by default), so a restart or one slow answer doesn't notify. Its time is the first check ServiceControl didn't answer. Zero notifies at the first unanswered check.
- **`ServiceControlRestored`**, at the first check ServiceControl answers again, only after a `ServiceControlUnreachable`.

The health monitor sends its view as a local message, and a handler notifies it like any event: in the outbox transaction, compared with the last notified state, which is stored like the other subjects' (3.3), with one subject for the instance at `ServiceControl.Url`. So each state is notified once: a restart during an outage doesn't notify it again, and a restart while ServiceControl answers doesn't notify a recovery. If the message can't be sent, for example because the transport is down too, the next check tries again.

Only the Error instance is checked, because it's the one Hikyaku knows. The events have no endpoint, so a rule with an endpoint pattern never matches them.

## 4. Transport and storage configuration

### 4.1 Principles

1. **Use ServiceControl's names and values.** Admins copy the `TransportType` and connection string from the ServiceControl Error instance. Hikyaku understands the same values and the same ServiceControl-specific connection string options ([docs](https://docs.particular.net/servicecontrol/transports)). This also guarantees a matching topology: RabbitMQ routing, the Azure Service Bus topic layout, the SQL subscription table.
2. **Transport settings come from configuration only.** That means environment variables, `appsettings.json`, or a mounted secret file, never the UI or the database. The endpoint can't depend on its own database for startup, and the connection string never reaches a browser. The UI shows the transport type and connection health only.
3. **Hikyaku doesn't create queues or tables in normal operation.** Like ServiceControl containers, it has a **setup mode** (`--setup`). Setup mode creates queues and transport infrastructure, the outbox table and Hikyaku's tables (versioned SQL scripts, see 4.7), then exits. Normal runs need only send/receive/subscribe rights on the transport and data read/write rights on the database. Deployments that don't want a separate setup step can use `--setup-and-run`, as with ServiceControl (section 9).
4. **Hikyaku reports its own health.** Transport, database, ServiceControl events and deliveries are checked continuously and shown on a health page (7.1), not only in logs.

### 4.2 Settings

All settings can be supplied as environment variables (`HIKYAKU_` prefix, `_` separators) or in `appsettings.json` (`Hikyaku:` section). Any environment variable can instead be read from a file by adding a `_FILE` suffix, e.g. `HIKYAKU_CONNECTIONSTRING_FILE=/run/secrets/transport`, for Docker and Kubernetes secrets. A setting with several values takes them in one string, separated by commas or semicolons, as in ServiceControl: `HIKYAKU_OUTBOUND_ALLOWEDNETWORKS=10.20.0.0/16,10.30.0.0/16`. A double underscore between sections, as in .NET's own environment variables, isn't recognized, and the setting is silently left out.

| Setting | Env var | Default | Notes |
| --- | --- | --- | --- |
| `TransportType` | `HIKYAKU_TRANSPORTTYPE` | none (required) | See 4.3 |
| `ConnectionString` | `HIKYAKU_CONNECTIONSTRING` | none (required, except Learning) | Same format as ServiceControl |
| `IncludeLearningTransport` | `HIKYAKU_INCLUDELEARNINGTRANSPORT` | `false` | Must be `true` to use `LearningTransport`, see 4.3 |
| `EndpointName` | `HIKYAKU_ENDPOINTNAME` | `Hikyaku` | Input queue name. Change it to run several Hikyaku instances on one broker |
| `ErrorQueue` | `HIKYAKU_ERRORQUEUE` | `hikyaku.error` | Must not be a ServiceControl error queue, see the guard below |
| `ServiceControlErrorQueue` | `HIKYAKU_SERVICECONTROLERRORQUEUE` | `error` | Fallback for the guard when `ServiceControl.Url` isn't set or can't be reached |
| `Transport.ASBS.Topology` | `HIKYAKU_TRANSPORT_ASBS_TOPOLOGY` | none | Azure Service Bus only: ServiceControl's custom topology JSON, see 4.4 |
| `MaximumConcurrencyLevel` | `HIKYAKU_MAXIMUMCONCURRENCYLEVEL` | `4` | |
| `Health.NoEventsWarningAfter` | `HIKYAKU_HEALTH_NOEVENTSWARNINGAFTER` | `1.00:00:00` | See 7.1 |
| `Health.ConsecutiveFailuresWarning` | `HIKYAKU_HEALTH_CONSECUTIVEFAILURESWARNING` | `5` | See 7.1 |
| `Health.ServiceControlUnreachableAfter` | `HIKYAKU_HEALTH_SERVICECONTROLUNREACHABLEAFTER` | `00:05:00` | How long ServiceControl may not answer before `ServiceControlUnreachable` is notified, up to a day. See 3.7 |
| `Outbound.AllowHttp` | `HIKYAKU_OUTBOUND_ALLOWHTTP` | `false` | Allows plain HTTP destinations, for development only. See 5.5 |
| `Outbound.AllowedNetworks` | `HIKYAKU_OUTBOUND_ALLOWEDNETWORKS` | none | Networks deliveries may reach even though they're private, in CIDR notation, separated by commas or semicolons, e.g. `10.20.0.0/16,10.30.0.0/16`. See 5.5 |

#### Error queue guard

If Hikyaku's failures land in ServiceControl's error queue, every failure to process a `MessageFailed` creates a new `MessageFailed`, and the loop never ends (section 2). Documentation alone isn't enough, so Hikyaku checks in three ways:

1. **At startup, against ServiceControl's real settings.** When `ServiceControl.Url` is set (5.2), Hikyaku reads `GET {ServiceControl.Url}/api/configuration`. That endpoint is anonymous and returns ServiceControl's `transport.error_queue` and `transport.error_log_queue`. Startup fails if `ErrorQueue` matches either of them, or Hikyaku's own input queue. Names are compared case-insensitively, after the same transport-specific name conversion the transport applies.
2. **Fallback.** Without `ServiceControl.Url`, or when ServiceControl can't be reached at startup, the check uses `ServiceControlErrorQueue` and logs a warning that it couldn't verify the real value. The health page repeats the check once ServiceControl is reachable.
3. **At runtime, as a tripwire.** If a `MessageFailed` arrives whose `ProcessingEndpoint` is Hikyaku's own endpoint name, ServiceControl is ingesting Hikyaku's failures. Hikyaku then doesn't forward that event, which breaks the loop, and the health status becomes `Unhealthy` with an explanation. This catches cases the name check can't, such as a broker-level forward from `hikyaku.error` to `error`.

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
- **Connection string = storage directory,** with `%VAR%`-style environment variables expanded on every OS (e.g. `%TEMP%\.learningtransport`, `%HOME%/.learningtransport`). If it's empty, Hikyaku walks up from the application directory to the first folder containing a `.sln` or `.slnx` file and uses `.learningtransport` there. If there's no such folder, as in a container, startup fails and asks for an explicit path. This matches ServiceControl.
- **`RestrictPayloadSize = false`,** as in ServiceControl.
- **Full local loop:** point Hikyaku, the DevPublisher, and a ServiceControl instance running on the Learning transport (e.g. the Platform Sample) at the same directory. Hikyaku then receives real ServiceControl events without a broker.

#### Native and subscription-based publish/subscribe

Every v1 transport subscribes natively, so no publisher registration is needed. Among the transports ServiceControl supports:

- **MSMQ** is the only one that is purely subscription-based (message-driven): the subscriber sends a subscription message to the publisher's queue. ServiceControl supports it only on Windows.
- **SQL Server, Azure Storage Queues and Amazon SQS** run ServiceControl's publisher in message-driven compatibility mode. ServiceControl publishes natively, and also to any subscriber that registered the old way. Hikyaku always subscribes natively on them.
- The others, including **PostgreSQL** and **IBM MQ**, are native only.

So the only future transport that needs publisher registration is MSMQ, which also needs Windows. The `ServiceControlInstanceName` setting is therefore dropped from v1 and comes back only if MSMQ support is added.

#### Transport factory

A `TransportFactory` maps `TransportType` to a configured `TransportDefinition`. Each transport has a `ConnectionStringParser` that removes the ServiceControl-specific options before passing the rest to the transport.

#### Reusing ServiceControl's transport code

The goal is guaranteed parity with ServiceControl's transport names, connection-string options and topology. ServiceControl keeps this code in `src/ServiceControl.Transports*`: one `TransportCustomization` per transport, a `transport.manifest` with names and aliases, and parsing helpers. Referencing those classes directly is attractive but doesn't work as-is:

- **They aren't published as packages.** They're built only as part of the ServiceControl solution and loaded at runtime from a manifest through an `AssemblyLoadContext`.
- **The base class configures the endpoint for ServiceControl.** `ConfigureDefaultEndpointSettings` disables the outbox and auto-subscribe, and some customizations turn off delayed delivery (RabbitMQ and Azure Storage Queues create the transport with delayed delivery disabled). Hikyaku needs the outbox, delayed retries (3.4) and throttling (3.5).
- **Dependencies:** `ServiceControl.Transports` references `ServiceControl.Infrastructure` and `ServiceControl.Configuration`, which bring logging, telemetry and other packages Hikyaku doesn't need. The customizations also carry queue-length and broker-throughput code.
- **License:** ServiceControl's source is under RPL 1.5. Compiling its files into Hikyaku makes those parts subject to it, which affects how Hikyaku can be licensed.

The parts worth sharing are the self-contained ones: the manifests and the connection-string parsing (`ConnectionStringParser` and `ConnectionSettings` for Azure Service Bus, `ConnectionStringExtensions` for SQL Server, `RabbitMQTransportExtensions` for RabbitMQ). Proposal for v1:

1. **Parity tests in CI.** A scheduled job checks out the latest ServiceControl release tag, reads every `transport.manifest`, and fails if a transport name or alias for a v1 transport is unknown to Hikyaku. Contract tests run the same sample connection strings, with every ServiceControl-specific option, through Hikyaku's parsers and through ServiceControl's, and compare the resulting settings.
2. **Hikyaku keeps its own `TransportFactory`,** so it controls outbox, delayed delivery and subscriptions.
3. **Longer term,** ask for the parsing helpers and manifests to be published as a small package, e.g. `ServiceControl.Transports.Configuration`. Then Hikyaku references them, and the parity tests become a safety net (section 12).

Compiling the files in via a git submodule pinned to a ServiceControl release is the fallback if the package doesn't happen, subject to the license point above.

### 4.4 Transport-specific details

#### RabbitMQ

- Supported ServiceControl options: `UseExternalAuthMechanism`, `DisableRemoteCertificateValidation` (logs a warning), `ManagementApiUrl`, `ManagementApiUserName`, `ManagementApiPassword`, `ValidateDeliveryLimits`. They're read as ServiceControl reads them: a missing or unparsable flag counts as `false`, except `ValidateDeliveryLimits`, which defaults to `true`. An `amqp://` or `amqps://` URI carries no options. Without `ManagementApiUrl`, the transport infers the management API from the broker address.
- ServiceControl's older type names and the retired `RabbitMQ.ConventionalRouting` and `RabbitMQ.DirectRouting` values are accepted and mapped to the classic-queue types, as ServiceControl migrates them.
- Exchanges and queues are durable, as ServiceControl requires.
- Unlike ServiceControl, which turns it off, delayed delivery stays on: Hikyaku's retries need it. Setup mode creates its infrastructure.

#### Azure Service Bus

- The topology must match ServiceControl's:
  - **Topic-per-event (default from ServiceControl 6.4).** Events are published to topics named after the event type, e.g. `servicecontrol.contracts.messagefailed`. Hikyaku subscribes to those topics.
  - **Single topic.** If ServiceControl uses a `TopicName=` option, Hikyaku must use the same value. ServiceControl then publishes every event to that topic, through the transport's migration topology, so Hikyaku subscribes to all of its events there.
  - **Custom topology.** If ServiceControl uses a custom mapping (`ServiceControl_Transport_ASBS_Topology`), the same JSON goes in `HIKYAKU_TRANSPORT_ASBS_TOPOLOGY`.
- Supported ServiceControl options: `TopicName`, `TransportType=AmqpWebSockets`, `EnablePartitioning`, `HierarchyNamespace`. `QueueLengthQueryDelayInterval` is accepted and ignored. Connection strings ServiceControl refuses are refused with the same rules: `sb://` or a trailing `/` on a bare namespace, `ClientId` without managed identity, and a missing `Endpoint`.
- **Managed identity**, as in ServiceControl:
  - a bare fully-qualified namespace uses `DefaultAzureCredential`; this also covers certificate auth through the `AZURE_*` environment variables;
  - `Authentication=Managed Identity` (with optional `ClientId=`) uses `ManagedIdentityCredential`.
- The transport's name-shortening rules must not be overridden, or the subscription won't match ServiceControl's entities.
- Least privilege: Hikyaku needs to receive on its own queue and send to it. Setup mode additionally needs rights to manage entities.

#### SQL Server

- Supported ServiceControl options: `Queue Schema` (applies to Hikyaku's own queues, and to the subscription table unless `Subscriptions Table` names a schema), `Subscriptions Table=<table>[@schema[@catalog]]`, parsed as the transport parses addresses, with brackets for names containing `@`. ServiceControl's `QueueLengthQueryDelayInterval` and `QueueLengthQueryMaxDelayInterval` are removed and ignored, so a connection string copied from ServiceControl works as-is.
- ServiceControl's older type names for SQL Server are accepted.
- Setup mode creates the input queue, error queue and delayed-delivery table. Unlike ServiceControl, delayed delivery stays on: Hikyaku's retries need it. The schema in `Queue Schema` must already exist.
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

`hikyaku --unsubscribe` unsubscribes from every contract event and exits. On native publish/subscribe transports, this removes the subscriptions and bindings, so events stop piling up in a queue nobody reads. Run it with the same settings as a normal run. It uses the transport's subscription manager directly, because a send-only endpoint can't unsubscribe and a receiving one would process the queue. It never touches the database, and leaves the messages already in the queue: delete the queue, the error queue and the database afterwards.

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
| `AuditLog.CleanupEnabled` | `HIKYAKU_AUDITLOG_CLEANUPENABLED` | `true` | See 5.7 |
| `Cleanup.Interval` | `HIKYAKU_CLEANUP_INTERVAL` | `01:00:00` | How often expired rows are removed |

Notes:

- **Schema changes are versioned SQL scripts, not EF Core migrations.** EF Core migrations write the schema name into each migration when it's generated, which conflicts with a configurable `Database.Schema`. Setup applies the scripts in `Hikyaku.Storage/Scripts/{engine}` in order, replacing a `{schema}` placeholder, and records each applied version in a `SchemaVersions` table. EF Core is still used for data access, with the schema set at runtime.
- **Sharing a database is fine, sharing a schema isn't.** Hikyaku can use the same database server, or the same database, as ServiceControl or the SQL Server transport. Keep the `hikyaku` schema separate so permissions and backups can be scoped.
- **Authentication in the cloud:**
  - SQL Server: use `Authentication=Active Directory Managed Identity` (or another Microsoft Entra mode supported by `Microsoft.Data.SqlClient`) in the connection string.
  - PostgreSQL: token authentication (Microsoft Entra ID, AWS RDS IAM) is v2.
- **Authentication on-premises,** e.g. everything in containers on your own hosts, where there's no managed identity:
  - **Passwords from secret files, not plain environment variables.** Every setting can also be read from a file: `HIKYAKU_DATABASE_CONNECTIONSTRING_FILE=/run/secrets/hikyaku-db` reads the value from that file. This works with Docker and Kubernetes secrets, which mount as files, and keeps passwords out of `docker inspect` and process listings. The same applies to the transport connection string.
  - **PostgreSQL client certificates:** `SSL Mode=VerifyFull;SSL Certificate=/run/secrets/hikyaku.crt;SSL Key=/run/secrets/hikyaku.key` in the connection string, with `cert` authentication in `pg_hba.conf`. No password at all.
  - **SQL Server:** SQL authentication with the password from a secret file. Windows integrated authentication from a Linux container needs Kerberos (a keytab and `krb5.conf` mounted into the container). `Microsoft.Data.SqlClient` supports it, but it isn't tested or documented in v1.
  - Use TLS to the database in every case (`Encrypt=Strict` on SQL Server, `SSL Mode=VerifyFull` on PostgreSQL).
- **Cleanup:** SQL Persistence removes expired outbox rows by itself. A hosted service removes expired subject-state, delivery log, audit log and error-queue entry rows every hour, or at the interval set in `Cleanup.Interval`.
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
  - Redirect URI: `https://hikyaku.example.com/signin-callback`
  - Silent renew URI: `https://hikyaku.example.com/silent-renew`, a second redirect URI, used by the hidden frame that renews tokens
  - Post-logout redirect URI: `https://hikyaku.example.com/`
  - Allowed origin (CORS): `https://hikyaku.example.com`, where the IdP asks for one, since the browser calls the token endpoint from Hikyaku's origin
- Tokens are issued for the ServiceControl API audience. One sign-in works for both tools, and the same IdP users and roles apply.
- Safety rules for discovery:
  - The ServiceControl URL must be HTTPS. Plain HTTP is allowed only when `Authentication.RequireHttpsMetadata=false`, which logs a warning.
  - Discovery runs **once at startup**. Nothing changes at runtime. If the fetch fails, startup fails: Hikyaku never falls back to running without auth. `--setup` skips it, since it serves no requests.
  - If ServiceControl reports `enabled: false`, Hikyaku refuses to start unless `Authentication.Enabled=false` is set explicitly in Hikyaku (development).
  - Any discovered value can be overridden or pinned in Hikyaku's own settings. Pinning `Authority` is recommended in production, so a tampered or misconfigured discovery endpoint can't change which issuer is trusted.
  - The `authority` ServiceControl returns is where ServicePulse signs in: `Authentication.ServicePulse.Authority` when set, otherwise ServiceControl's own authority. If the two differ, e.g. an Entra ID `/v2.0` sign-in authority in front of a v1 API, pin `Authority` to the issuer of the access tokens.
  - `GET /api/auth/configuration` passes on ServicePulse's `client_id`, `api_scopes` and `scopes`. Any `Authentication.Spa.*` setting replaces the value from ServiceControl, and `scopes` is then composed the same way ServiceControl does: the API scopes, `openid profile email`, and `offline_access` unless `Spa.OfflineAccessScopeEnabled=false`.

**Trade-off of mode A.** A token obtained in Hikyaku is valid against ServiceControl, and the reverse. In practice it's the same people with the same roles, but the scope of a stolen token is wider. Mode B avoids this.

#### Mode B: `Explicit`

Hikyaku has its own app registrations (an API audience such as `api://hikyaku`, plus a SPA client) in the same or a different IdP. The SPA client gets the same redirect URIs as in mode A. The setting names are the same as ServiceControl's:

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

Hikyaku uses ServiceControl's three role names ([docs](https://docs.particular.net/servicecontrol/security/configuration/authorization)). The split is by what changes: writers change existing configuration, admins decide what exists.

| Role | Hikyaku permissions |
| --- | --- |
| `reader` | View status, destinations (secrets masked), rules, delivery log |
| `writer` | `reader` + edit existing destinations and rules (including enabling, disabling and replacing secrets), send a test notification, acknowledge error-queue entries (3.6) |
| `admin` | `writer` + create and delete destinations and rules; view the config audit log |

- With `RoleBasedAuthorizationEnabled=false` (the default, as in ServiceControl), every authenticated user is `admin`. A startup warning recommends enabling it.
- The roles claim can be a flat name or a dotted path (`realm_access.roles`), and can be a string or an array, as in ServiceControl.
- Requests without the subject ID and name claims (`SubjectIdClaim`, default `sub`, and `SubjectNameClaim`, default `preferred_username`, as in ServiceControl) are rejected, because the audit log needs both. This applies with RBAC off too, since every change is audited.
- **Editing can redirect notifications.** Replacing a destination's URL is an edit, so a writer can send notifications somewhere else. Every such change is in the audit log (5.7), and the Zapier preset still locks the host (5.5). If that's too permissive, changing a URL could be restricted to `admin`; v1 keeps the simple split.

### 5.4 Secrets at rest

- Destination secrets (webhook URL, HMAC signing key) are encrypted with ASP.NET Core Data Protection before they're written to the database.
- The key ring is kept **outside the database**, so a leaked database dump or backup doesn't contain the keys that decrypt it.
  - Default: a mounted volume (`/keys`) in a container, set with `DataProtection.KeysDirectory` (`HIKYAKU_DATAPROTECTION_KEYSDIRECTORY`). Outside a container the ASP.NET Core default location is used unless the setting is set.
  - Production: Azure Key Vault (`Hikyaku:DataProtection:*` settings), or a mounted directory with stricter permissions.
  - Storing the key ring in the database (the EF Core key store) is deliberately not offered.
- The API never returns a secret. Responses include a masked URL (`https://hooks.zapier.com/hooks/catch/****/****/`), header names with masked values, and a `hasSigningSecret` flag. Updating a destination without a new secret keeps the existing one: an omitted URL or signing secret is kept, an empty signing secret removes it, and a header sent with a null value keeps its stored value.
- Webhook URLs, tokens and connection strings never appear in logs, traces or exception messages. A redaction pass runs on `HttpRequestException` messages, and outbound HTTP logging is off.
- Database backups contain ciphertext. Without the key ring the secrets can't be recovered, which is intentional. The key ring must be backed up separately.

### 5.5 Outbound requests (SSRF guard)

Admins can enter any URL and the server calls it from inside the network, so all deliveries go through one hardened `HttpClient`:

- **HTTPS only.** Plain HTTP is allowed only when `Hikyaku:Outbound:AllowHttp=true`, for development.
- **IP filtering at connect time.** A `SocketsHttpHandler.ConnectCallback` resolves the host and rejects loopback, private (RFC 1918, RFC 4193), link-local (including `169.254.169.254` cloud metadata), CGNAT, multicast and unspecified addresses. Filtering when connecting, not when validating the URL, also defeats DNS rebinding.
- **Exceptions** go through an explicit `Hikyaku:Outbound:AllowedNetworks` list (CIDR, separated by commas), for on-prem webhook receivers.
- **No redirects** (`AllowAutoRedirect=false`). A 3xx is recorded as `Rejected`.
- **No HTTP client logging.** The `IHttpClientFactory` default loggers write request URLs, so they're removed from the delivery client.
- **No HTTP tracing.** The handler has no `ActivityHeadersPropagator`, so .NET neither records an HTTP span (it would contain the URL path) nor sends `traceparent` and `tracestate`, which would hand Hikyaku's trace IDs to third parties. Tracing deliveries (#22) needs a span of Hikyaku's own with the masked URL.
- **Timeouts and size limits:** 10s request timeout, 64 KB cap on the response body read, and the body is never stored.
- **Proxy:** none unless configured.
- **Zapier preset:** the host must be `hooks.zapier.com`, so a typo can't send data elsewhere.

### 5.6 Data minimization

- Message bodies and headers are **never** forwarded in v1.
- Exception messages (`MessageFailed`) and failure reasons (`CustomCheckFailed`) are free text that can contain business data. They're forwarded only when the destination has *Include exception/failure text* on (default **off**). Exception **type**, endpoint, message type, host and timestamps are always included.
- The delivery log stores metadata only: notification ID, event type, destination, attempt, outcome, HTTP status, duration, and a short error category. It stores no payload and no response body. Retention is configurable (default 30 days).

### 5.7 Config audit log

Every create, update or delete of a destination or rule, and every acknowledgement of an error-queue entry, is recorded with **the user who made the change**: their OIDC subject ID (`sub`, or the configured subject claim) and display name. Each entry also has the timestamp, action, entity, and the changed field names (secret values are never recorded). The log is visible to `admin`, written to the `Hikyaku.Audit` log category as structured JSON, and kept 1 year by default (`AuditLog.Retention`, `HIKYAKU_AUDITLOG_RETENTION`, e.g. `730.00:00:00`). Expired entries are deleted with the other expired rows (4.7), hourly by default. Teams whose own tools read the `AuditLog` table and decide when entries go can turn this off with `AuditLog.CleanupEnabled=false` (`HIKYAKU_AUDITLOG_CLEANUPENABLED`); Hikyaku then logs a warning at startup and never deletes audit log entries; the other tables are still cleaned up. Exporting alone doesn't need it: the `Hikyaku.Audit` log category already carries every entry.

### 5.8 HTTP hardening

- **TLS:** Kestrel HTTPS with a certificate, or a reverse proxy. Forwarded-headers settings mirror ServiceControl's names and defaults:
  - `ForwardedHeaders.Enabled` (`HIKYAKU_FORWARDEDHEADERS_ENABLED`, default `true`) applies `X-Forwarded-For`, `-Proto` and `-Host`;
  - `ForwardedHeaders.TrustAllProxies` (default `true`) accepts them from any client, and logs a warning;
  - `ForwardedHeaders.KnownProxies` (IP addresses) and `ForwardedHeaders.KnownNetworks` (CIDR), separated by commas or semicolons, trust only those, and turn `TrustAllProxies` off when set. Unlike ServiceControl, which logs and skips them, an invalid entry stops startup.

  Production docs recommend listing the proxies. The headers matter for HSTS, which is sent only on HTTPS requests, and for the client address in logs.
- **Headers:** strict CSP (`default-src 'self'`, plus `connect-src` and `frame-src` for the IdP), `X-Content-Type-Options`, `Referrer-Policy: no-referrer`, `frame-ancestors 'self'`, and HSTS when HTTPS is on. `frame-ancestors` is `'self'` rather than `'none'` because the hidden frame that renews tokens without a refresh token ends on a Hikyaku page.
- **Anonymous endpoints:** only `/health`, `/health/ready`, `/api/auth/configuration` and the SPA static files. `/api/me` needs a token but no role, so the UI can tell a user without a role what's missing.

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

Common fields: name, enabled, include exception text, rate limit (count, window, limit mode and `MaxDelay`, see 3.5).

The rate limit is optional; without one, deliveries aren't limited. In the API it's an object, or null for no limit:

```json
"rateLimit": { "count": 20, "window": "00:10:00", "mode": "Throttle", "maxDelay": "1.00:00:00" }
```

- `count`: 1 to 10,000 deliveries per `window`, which is a whole number of seconds from 1 second to 1 day.
- `mode`: `Suppress` or `Throttle`. Left out, it's `Suppress` for Zapier and `Throttle` for webhooks.
- `maxDelay`: `Throttle` only, up to 7 days, 24 hours when left out.

### 6.2 Rules

A rule links a destination to a filter:

- **Event types:** a multi-select from the table in section 2.
- **Endpoint name:** optional; exact match or glob (`Sales.*`). Resolutions and edits carry only the failed message ID, so they take the endpoint recorded by the message's `MessageFailed` (3.3), and match the same rules as the failure. Archive and unarchive events are notified once per endpoint, for the same reason. If the failure predates Hikyaku, the endpoint is unknown, and a rule with an endpoint pattern doesn't match.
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
  "suppressedCount": 3,
  "source": "hikyaku"
}
```

`ServiceControlUnreachable` and `ServiceControlRestored` have no endpoint or host: they carry `serviceControlUrl`, the instance Hikyaku checks (`ServiceControl.Url`), and their titles are "ServiceControl isn't answering" and "ServiceControl is answering again". `suppressedCount` appears only on a delivery that follows deliveries the destination's rate limit suppressed (3.5). Test notifications sent from the API (section 7) carry `"test": true`; real ones don't have the field. The schema is versioned. Breaking changes bump `schemaVersion`, and each destination stays pinned to the version it was created with until an admin changes it.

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
| `ServiceControlUnreachable`, `ServiceControlRestored` | none: ServicePulse depends on the ServiceControl that's down |

Notes:

- **Message link.** `#/messages/{id}` is the canonical message route in 2.x. The older-looking `#/failed-messages/message/{id}` still exists in 2.x, but only as a redirect to it.
- **Integrated ServicePulse.** For ServicePulse hosted inside ServiceControl (6.13+), `ServicePulseUrl` is the ServiceControl instance's own URL.
- **Keeping it in one place.** The route table lives in a single `ServicePulseLinks` class with unit tests, so it's easy to update if a future ServicePulse major changes the routes.

## 7. API (v1)

All under `/api`, JSON, bearer auth unless noted.

| Method & path | Role | Purpose |
| --- | --- | --- |
| `GET /auth/configuration` | anonymous | SPA OIDC settings |
| `GET /me` | any signed-in user | Subject ID, name and the roles Hikyaku derived from the token |
| `GET /health-report` | reader | Detailed health, see 7.1 |
| `GET /error-queue`, `POST /error-queue/{id}/acknowledge` | reader / writer | Entries recorded in 3.6 |
| `GET /destinations`, `GET /destinations/{id}` | reader | Secrets masked |
| `PUT /destinations/{id}` | writer | |
| `POST /destinations`, `DELETE /destinations/{id}` | admin | |
| `POST /destinations/{id}/test` | writer | Sends a sample notification marked `"test": true` |
| `GET /rules?destination=`, `GET /rules/{id}` | reader | |
| `PUT /rules/{id}` | writer | |
| `POST /rules`, `DELETE /rules/{id}` | admin | |
| `GET /deliveries?destination=&outcome=&eventType=&from=&to=&before=&limit=` | reader | Delivery log, newest first, paged |
| `GET /audit-log?before=&limit=&entityId=&from=&to=` | admin | Config changes, newest first, paged |

Orchestrator probes, anonymous and minimal: `GET /health` (liveness) and `GET /health/ready` (endpoint started, database reachable). They return only a status, so they leak nothing.

### 7.1 Health page

`GET /api/health-report` (role `reader`) and the Health page in the UI show Hikyaku's own health. The overall status is `Healthy`, `Degraded` or `Unhealthy`, and each check says why.

| Area | What's shown | Degraded / Unhealthy when |
| --- | --- | --- |
| Instance | Version, uptime, transport type, endpoint name, storage type | |
| Transport | Input queue, time of the last message received, last critical error | Unhealthy: the endpoint isn't running, or NServiceBus raised a critical error in the last 10 minutes and no message arrived since. Transports raise one when they keep failing to receive, as when the broker goes away. Degraded: an older critical error with no message since |
| Database | Reachable, round-trip time, schema scripts up to date | Unhealthy: unreachable or scripts pending |
| ServiceControl | Last event received, per event type; `ServiceControl.Url` reachable; error queue guard result (4.2) | Degraded: ServiceControl doesn't answer over HTTP within 5 seconds (any response counts); a longer outage is also notified (3.7). Not Unhealthy: Hikyaku keeps delivering, since events come through the transport. Unhealthy: the error queue tripwire fired. No event for `Health.NoEventsWarningAfter` (default 24 hours) is a notice, shown as Quiet, and doesn't change the status: it may be a configuration problem, or a system where nothing failed |
| Deliveries | Per destination: last success, last failure, consecutive failures, counts by outcome for the last hour and 24 hours, deliveries waiting on throttling (3.5) | Degraded: a destination has `Health.ConsecutiveFailuresWarning` (default 5) consecutive failures |
| Error queue | Unacknowledged entries in `hikyaku.error` (3.6), with a link to the list | Degraded: any unacknowledged entry |
| Secrets | Data Protection key ring readable, time until the active key expires | Unhealthy: the key ring can't be read, so no delivery can decrypt its URL |

- **Where the numbers come from:** delivery and error-queue figures are queried from the database, so they survive restarts. Transport and processing figures come from in-process counters since startup. The same values are exported as OpenTelemetry metrics (section 9), so external monitoring sees what the page shows.
- **"No events" is the most common problem.** The usual cause is `EnableExternalIntegrationsPublishing` being off in ServiceControl. ServiceControl's configuration API doesn't return that setting, so the page shows it as a checklist item next to the warning.
- **Checks run in the background** every 30 seconds and the page shows the last result, so opening the page doesn't load the database or ServiceControl.

## 8. UI (SPA)

- **Stack:** Vue 3 + TypeScript + Vite, the same stack as ServicePulse, so it's familiar to the people who'd maintain both.
- **Packaging:** built into `wwwroot` of the host at publish time and served by ASP.NET Core with a fallback to `index.html`.
- **Pages:**
  - **Health:** the checks in 7.1, the setup checklist, and the error-queue entries (3.6). This is the landing page.
  - **Destinations:** list, create/edit with write-only secret fields, test button.
  - **Rules.**
  - **Deliveries:** filterable log.
  - **Audit log:** admin only.
- **Log pages** (Deliveries, Audit log) work like ServicePulse's message list: the filters are in the URL, so a link reproduces the view, and every change runs the query. The time range offers quick ranges (last 15 minutes to last 7 days, today, yesterday), no time filter, or a custom range; relative ranges slide on each query. Deliveries default to the last 24 hours, the audit log to everything. Timestamps show the time alone today, "yesterday" or the weekday in the past week, and how long ago; the full time in local time and UTC is on hover, and a switch, remembered per browser, shows every time in UTC. Auto-refresh (off by default, remembered per browser) highlights the rows that arrived.
- The UI hides actions the user's role can't perform. The API enforces the same rules independently.
- **Light and dark themes:** the UI follows the operating system's setting (`prefers-color-scheme`). All colours are CSS variables in `src/ui/src/styles.css`, and each theme keeps text at 4.5:1 contrast or more (WCAG AA). There's no in-app toggle.

## 9. Deployment

- **Container image:** `hikyaku`, built by the `Dockerfile` at the repository root: the UI in a Node stage, then `dotnet publish` on the .NET SDK, on the default ASP.NET runtime image, which includes ICU for SQL Server. It adds the Kerberos library, which Npgsql and SqlClient load for integrated authentication. It runs as the image's non-root `app` user, listens on port 8080, logs JSON to stdout, and declares the volume `/keys` (Data Protection key ring). Storage is an external SQL Server or PostgreSQL database (4.7). CI builds the image and starts it with RabbitMQ and PostgreSQL on every pull request. Publishing a GitHub release pushes it to `ghcr.io/mauroservienti/hikyaku` for `linux/amd64` and `linux/arm64`, each built on a native runner, with provenance and an SBOM. It's tagged with the version, plus `major.minor`, `major` and `latest` for stable releases.
- **Commands:**
  - default: run.
  - `--setup`: create queues and transport infrastructure, the schema, the outbox table and Hikyaku's tables, then exit. This and `--setup-and-run` are the only modes that need rights to create queues or change the schema.
  - `--setup-and-run`: run setup, then keep running normally, as ServiceControl's option of the same name does. Use it when a separate setup container or job isn't wanted. The trade-off is that the running process keeps the elevated credentials.
  - `--unsubscribe`: decommission, then exit.
- **Single instance in v1.** The outbox and the rate-limit saga would already work with several instances, since they live in the shared database. The rule cache would not: it's invalidated in-process when the API changes rules, so the other instances wouldn't see the change. The key ring wouldn't either: each instance has its own `/keys` volume, so it can't decrypt destinations saved through another instance. Scale-out is v2 and needs cache invalidation across instances, e.g. a version row checked periodically, and a key ring shared through the database.
- **Observability:** OpenTelemetry traces and metrics (NServiceBus instrumentation plus `hikyaku.deliveries` counters by outcome and destination type). Logs go to stdout as JSON.

### Deployment guide and examples

[deployment.md](deployment.md) is the operator's guide: prerequisites, commands, secrets through `_FILE` variables, the key ring, the reverse proxy, probes, upgrades and decommissioning. `deploy/compose` has one example per transport (RabbitMQ, SQL Server, Azure Service Bus). Each runs a `hikyaku-setup` service with `--setup` before every start, and Hikyaku once it has completed, reading connection strings from Docker secrets.

## 10. Solution layout

```text
src/
  Hikyaku/                    ASP.NET Core host: API, NServiceBus endpoint, SPA hosting, CLI modes
  Hikyaku.Transports/         TransportFactory, ServiceControl connection-string parsers
  Hikyaku.Delivery/           Notification model, payload rendering, SSRF-guarded HttpClient, recoverability policy
  Hikyaku.Storage/            EF Core context bound to the SQL Persistence session, schema scripts for SQL Server and PostgreSQL
  ui/                         Vue 3 + TypeScript SPA
tools/
  Hikyaku.DevPublisher/       Publishes sample ServiceControl.Contracts events on the Learning transport
tests/
  Hikyaku.Tests/              Unit tests (parsers, keys, rules, SSRF guard, policy)
  Hikyaku.AcceptanceTests/    Learning transport + PostgreSQL/SQL Server containers + DevPublisher + stub webhook receiver
docs/
  design.md
  deployment.md               Operator's guide
deploy/compose/               Compose examples per transport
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
7. **Packaging:** container image, docs, compose examples. Done: see section 9 and [deployment.md](deployment.md).

## 12. Open questions

1. **Mode A client reuse.** Some IdPs limit redirect URIs per client, or reject a second origin for a SPA client. If that's common, should mode B be the default?
2. **Rules model (to be discussed separately).** v1 rules are filters (6.2). Ideas to cover in that discussion:
   - **Digest by default, escalate on spikes.** A `MessageFailed` triggers nothing on its own and goes into an hourly or daily digest. If the failure rate rises, e.g. above a threshold per endpoint per window, notify immediately.
   - **Bulk operations.** ServicePulse bulk actions produce one event per message (section 2). Resolution and retry events from one bulk action could be coalesced into a single notification instead of relying on rate limits.
   - How digests interact with throttling (3.5) and the subject state (3.3).
3. **A package for ServiceControl's transport configuration.** Would Particular publish the transport manifests and connection-string parsing as a package (4.3)? That would replace Hikyaku's parsers and make parity automatic.
