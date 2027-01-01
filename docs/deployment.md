# Deploying Hikyaku

Hikyaku runs as one container next to a ServiceControl Error instance. It uses the same transport as ServiceControl, and its own SQL Server or PostgreSQL database. This guide covers the image, the commands, the settings that matter in production, and the compose examples in [`deploy/compose`](../deploy/compose). The design behind it is in [design.md](design.md), sections 4, 5 and 9.

## Before you start

- **ServiceControl publishes integration events.** Set `ServiceControl/EnableExternalIntegrationsPublishing` to `true` on the Error instance, or Hikyaku receives nothing.
- **The transport settings.** Copy `TransportType` and the connection string from the ServiceControl Error instance. Hikyaku understands the same values and ServiceControl's own connection string options. Supported: `RabbitMQ.*`, `SQLServer` and `NetStandardAzureServiceBus`.
- **A database.** PostgreSQL or SQL Server. The database must exist; Hikyaku creates its schema (`hikyaku` by default) and tables in it. On the SQL Server transport it can be the transport's database.
- **Sign-in.** By default Hikyaku reads the identity provider from ServiceControl, so `HIKYAKU_SERVICECONTROL_URL` must point at the Error instance, and ServiceControl must have authentication enabled. A few sign-in settings must still be copied from ServiceControl: see [Sign-in settings](#sign-in-settings). See design section 5.2 for the alternatives.
- **Hikyaku at the identity provider.** The UI signs in as ServicePulse's client, so ServicePulse's app registration must accept Hikyaku's URLs. See [Registering Hikyaku at the identity provider](#registering-hikyaku-at-the-identity-provider).
- **An NServiceBus license.** Hikyaku is an NServiceBus endpoint. Supply the license as the `PARTICULARSOFTWARE_LICENSE` environment variable (the license text), or mount the file at `/usr/share/ParticularSoftware/license.xml`. Without one, NServiceBus logs that it runs on a trial license.

## Registering Hikyaku at the identity provider

Hikyaku's UI signs in with the client ID that ServiceControl gives ServicePulse (`Authentication.ServicePulse.ClientId`). Add Hikyaku's URLs to that app registration at the identity provider, next to ServicePulse's own; nothing changes in ServiceControl. With Hikyaku's own client (design section 5.2, mode B), add them to that client instead.

| What | Value |
| --- | --- |
| Redirect URIs | `https://hikyaku.example.com/signin-callback` and `https://hikyaku.example.com/silent-renew` |
| Post-logout redirect URI | `https://hikyaku.example.com/` |
| Allowed origin (CORS) | `https://hikyaku.example.com` |

Use the address users type, as the reverse proxy serves it. Without the redirect URIs, the first sign-in fails with a redirect URI mismatch. Without the allowed origin, the provider accepts the sign-in, but the browser can't exchange the code for a token, and the UI fails to start.

Where to add them:

| Identity provider | Redirect URIs | Post-logout redirect URI | Allowed origin |
| --- | --- | --- | --- |
| Microsoft Entra ID | **Authentication** > **Single-page application** redirect URIs | Add it as a redirect URI too: Entra only accepts post-logout redirects that are registered redirect URIs | Not needed: Entra allows the origins of single-page application redirect URIs |
| Keycloak | Client > **Valid redirect URIs** | **Valid post logout redirect URIs** | **Web origins** |
| Okta | App integration > **Sign-in redirect URIs** | **Sign-out redirect URIs** | **Security** > **API** > **Trusted Origins**, with CORS enabled |
| Auth0 | Application > **Allowed Callback URLs** | **Allowed Logout URLs** | **Allowed Web Origins** |

## The image

Each [release](https://github.com/mauroservienti/Hikyaku/releases) publishes the image to the GitHub Container Registry, for `linux/amd64` and `linux/arm64`:

```shell
docker pull ghcr.io/mauroservienti/hikyaku:<version>
```

Replace `<version>` with the newest release, as the releases page lists it.

| Tag | Points to |
| --- | --- |
| `1.0.0`, `1.0.0-beta.1`, ... | That release |
| `1.0`, `1` | The newest stable release of that line |
| `latest` | The newest stable release. Pre-releases don't move it |

Pin a version: `--setup` has to run when the version changes (see [Upgrading](#upgrading)), so the image shouldn't change under a running deployment. Each image has a provenance attestation and an SBOM.

To build it yourself, from the repository root:

```shell
docker build -t hikyaku --build-arg VERSION=1.0.0-local .
```

The image:

- runs as the non-root `app` user (UID 1654);
- listens on port 8080 over HTTP: put a reverse proxy in front of it for TLS;
- logs JSON to stdout, at Information and above. To see each request Hikyaku makes to ServiceControl, set `Logging__LogLevel__System.Net.Http.HttpClient=Information`;
- keeps the Data Protection key ring in the `/keys` volume.

NServiceBus's startup diagnostics, which Particular's support may ask for, go to the log at Debug. To log them, set `Logging__LogLevel__Hikyaku.StartupDiagnostics=Debug` and restart Hikyaku.

## Commands

| Command | What it does | Rights it needs |
| --- | --- | --- |
| (none) | Runs Hikyaku | Runtime credentials |
| `--setup` | Creates the queues, the exchanges or topics, the subscriptions, the schema and the tables, then exits | Setup credentials |
| `--setup-and-run` | `--setup`, then runs | Setup credentials, kept while it runs |
| `--unsubscribe` | Removes Hikyaku's subscriptions to ServiceControl's events, then exits | Setup credentials for the transport |

Run `--setup` before the first start and after every upgrade. The compose examples do this with a `hikyaku-setup` service, which runs before every start. `--setup-and-run` is simpler, but the running process keeps the setup credentials.

### Setup and runtime credentials

Hikyaku's only credentials are the users in its two connection strings: `HIKYAKU_CONNECTIONSTRING` for the transport and `HIKYAKU_DATABASE_CONNECTIONSTRING` for the database. Give `--setup` connection strings with users that can create things, and run Hikyaku with users that can only use what setup created:

| | Setup user | Runtime user |
| --- | --- | --- |
| RabbitMQ | `configure`, `write` and `read` on the virtual host | `write` and `read`; `configure` can be empty (`'^$'`). Tags `management` and `policymaker`: the transport reads the broker's settings through the management API, and sets the delivery limit policy on Hikyaku's queue at its first start (#79 moves that to setup) |
| Azure Service Bus | `Manage` rights | `Send` and `Listen` rights. The subscriptions setup created are used as they are |
| SQL Server transport | Create tables in the transport's schema | `SELECT`, `INSERT`, `UPDATE` and `DELETE` on the transport's schema: the queues, the delayed messages and the subscriptions are tables |
| PostgreSQL database | Owns Hikyaku's schema, or can create it | `USAGE` on the schema; `SELECT`, `INSERT`, `UPDATE` and `DELETE` on its tables, including the ones later upgrades add |
| SQL Server database | Owns Hikyaku's schema, or can create it | `SELECT`, `INSERT`, `UPDATE` and `DELETE` on the schema (`GRANT ... ON SCHEMA::hikyaku`) |

For PostgreSQL, give the runtime role the rights on future tables too, so upgrades don't need new grants. Run this as the setup user, which owns the schema (the [compose examples](../deploy/compose/rabbitmq/postgres-init.sh) do it when the database is created):

```sql
CREATE ROLE hikyaku_app LOGIN PASSWORD '...';
CREATE SCHEMA IF NOT EXISTS hikyaku;
GRANT USAGE ON SCHEMA hikyaku TO hikyaku_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA hikyaku GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO hikyaku_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA hikyaku GRANT USAGE, SELECT ON SEQUENCES TO hikyaku_app;
```

On SQL Server, grants on the schema cover tables added later.

With the SQL Server transport and storage in the same database, one login can serve both connection strings, so there are two logins in all: one for setup, one for runtime.

## Settings

Settings are environment variables with the `HIKYAKU_` prefix, `_` between sections. A setting with several values takes them in one string, separated by commas or semicolons, as in ServiceControl: `HIKYAKU_OUTBOUND_ALLOWEDNETWORKS=10.20.0.0/16,10.30.0.0/16`. A double underscore between sections, as in .NET's own environment variables, isn't recognized, and the setting is silently left out. Design section 4.2 lists the settings. The ones every deployment sets:

| Variable | Example |
| --- | --- |
| `HIKYAKU_TRANSPORTTYPE` | `RabbitMQ.QuorumConventionalRouting` |
| `HIKYAKU_CONNECTIONSTRING` | ServiceControl's transport connection string |
| `HIKYAKU_STORAGETYPE` | `PostgreSQL` or `SQLServer` |
| `HIKYAKU_DATABASE_CONNECTIONSTRING` | `Host=postgres;Database=hikyaku;Username=hikyaku;Password=...` |
| `HIKYAKU_SERVICECONTROL_URL` | `https://servicecontrol.example.com:33333` |
| `HIKYAKU_SERVICEPULSEURL` | `https://servicepulse.example.com`, for links in notifications |
| `HIKYAKU_AUTHENTICATION_ROLEBASEDAUTHORIZATIONENABLED` | `true`, to use ServiceControl's `reader`, `writer` and `admin` roles |
| `HIKYAKU_AUTHENTICATION_ROLESCLAIM` | ServiceControl's `Authentication.RolesClaim`, e.g. `realm_access.roles` for Keycloak realm roles. Default `roles` |
| `HIKYAKU_AUTHENTICATION_AUTHORITY` | ServiceControl's `Authentication.Authority`, see [Sign-in settings](#sign-in-settings) |

### Sign-in settings

Hikyaku reads the identity provider from ServiceControl's `/api/authentication/configuration`, the endpoint ServicePulse uses. That endpoint only publishes what ServicePulse needs, so copy the rest from the ServiceControl Error instance:

| ServiceControl setting | Hikyaku variable | When |
| --- | --- | --- |
| `Authentication.Authority` | `HIKYAKU_AUTHENTICATION_AUTHORITY` | Recommended always; required when ServiceControl also sets `Authentication.ServicePulse.Authority` |
| `Authentication.RolesClaim` | `HIKYAKU_AUTHENTICATION_ROLESCLAIM` | When it isn't `roles` |
| `Authentication.SubjectIdClaim` | `HIKYAKU_AUTHENTICATION_SUBJECTIDCLAIM` | When it isn't `sub` |
| `Authentication.SubjectNameClaim` | `HIKYAKU_AUTHENTICATION_SUBJECTNAMECLAIM` | When it isn't `preferred_username` |

**The authority.** ServiceControl publishes where ServicePulse signs in: `Authentication.ServicePulse.Authority` when it's set, otherwise its own `Authentication.Authority`. Without `HIKYAKU_AUTHENTICATION_AUTHORITY`, Hikyaku reads the identity provider's metadata and signing keys from that address, and trusts the issuer the metadata names. That's only right when the two match. Set `HIKYAKU_AUTHENTICATION_AUTHORITY` to ServiceControl's `Authentication.Authority` when, for example:

- the sign-in authority is Entra ID's `https://login.microsoftonline.com/{tenant}/v2.0`, in front of an API that issues v1 tokens: the issuers differ;
- the sign-in authority is the address browsers use, such as `http://localhost:8088/realms/particular` in Docker Compose, and ServiceControl reads the metadata at an internal one, such as `http://keycloak:8080/realms/particular`: Hikyaku can't reach the browser's address either.

When Hikyaku can't validate tokens, sign-in at the identity provider still works, but every API call returns 401, so the UI keeps going back to sign in. Pin the authority in production in any case, so a misconfigured ServiceControl can't change which issuer Hikyaku trusts.

### Secrets

Add `_FILE` to any variable to read its value from a file: `HIKYAKU_CONNECTIONSTRING_FILE=/run/secrets/transport`. Use this with Docker or Kubernetes secrets for the connection strings, so passwords don't show in `docker inspect`. The compose examples do.

### The key ring

Destination URLs, signing secrets and header values are encrypted with the Data Protection key ring in `/keys`. Without it, Hikyaku can't decrypt them, and they must be entered again.

- Mount a persistent volume at `/keys`, writable by UID 1654.
- Back it up together with the database: a database backup is useless without the keys it was encrypted with.
- The keys are stored unencrypted on the volume, as the startup warning says. Protect the volume as you would the database.

### Behind a reverse proxy

Terminate TLS at a reverse proxy, and tell Hikyaku which proxies to trust, so it sees the original scheme and client address:

```shell
HIKYAKU_FORWARDEDHEADERS_KNOWNPROXIES=10.0.0.5            # or
HIKYAKU_FORWARDEDHEADERS_KNOWNNETWORKS=10.0.0.0/8
```

The settings and defaults are ServiceControl's: forwarded headers are on, and trusted from any client until proxies or networks are listed. Hikyaku logs a warning while it trusts every client.

### Webhook receivers on the internal network

Hikyaku delivers only over HTTPS, and refuses loopback, private, link-local (including cloud metadata), CGNAT and multicast addresses. It checks when it connects, so a public name that resolves to a private address is refused too (design section 5.5). Zapier destinations aren't affected. To deliver to a webhook receiver on the internal network, list the networks receivers live on:

```shell
HIKYAKU_OUTBOUND_ALLOWEDNETWORKS=10.20.0.0/16,fd00:1234::/48
```

Keep the list short: anyone who can edit destinations can then make Hikyaku call any address in those networks. `HIKYAKU_OUTBOUND_ALLOWHTTP=true` also allows plain HTTP, for development only: in production, receivers should use HTTPS, so notifications and their headers aren't sent in the clear.

## Health probes

- `GET /health`: liveness, answers as soon as the web server runs.
- `GET /health/ready`: readiness, healthy once the endpoint has started and the database answers.

Both are anonymous and return only a status. The full report, `GET /api/health-report`, and the health page in the UI need the `reader` role.

## ServiceControl's own health

ServiceControl monitors itself with [custom checks](https://docs.particular.net/servicecontrol/servicecontrol-instances/index.md#notifications-health-monitoring): error ingestion, failed imports, database and storage space, the Audit instances it queries, and more. It publishes them like the custom checks of any endpoint, so Hikyaku can notify about them. Add a rule to a destination with:

| Field | Value |
| --- | --- |
| Event types | `CustomCheckFailed` and `CustomCheckSucceeded` |
| Endpoint | `Particular.ServiceControl*` |

The endpoint of these checks is the instance's name, `Particular.ServiceControl` for the Error instance by default. The Audit instance sends its checks to the Error instance, which publishes them with `Particular.ServiceControl.Audit` by default. If the instances have other names, use those.

- Each check notifies when it fails, and when it passes again, not each time it runs.
- The payload names the check in `customCheckId` and `category`. ServiceControl's explanation, `failureReason`, is only sent when the destination has *Include exception text in payloads* on.
- The Monitoring instance has no custom checks.

When ServiceControl is down, it publishes nothing, so these notifications can't say so. Hikyaku tells you instead, with two events of its own:

- `ServiceControlUnreachable`, once ServiceControl hasn't answered Hikyaku's health check for 5 minutes. Change the delay with `HIKYAKU_HEALTH_SERVICECONTROLUNREACHABLEAFTER`, such as `00:10:00`; `00:00:00` notifies at the first check it doesn't answer, every 30 seconds.
- `ServiceControlRestored`, when it answers again.

They have no endpoint, so add them to a rule without one, not to the `Particular.ServiceControl*` rule above. Their payload names the instance in `serviceControlUrl`. Hikyaku checks the Error instance at `HIKYAKU_SERVICECONTROL_URL` only.

## Compose examples

Each folder in [`deploy/compose`](../deploy/compose) has a `compose.yml`, an `.env.example` and a `secrets.example`:

- [`rabbitmq`](../deploy/compose/rabbitmq): RabbitMQ, with a PostgreSQL database for Hikyaku.
- [`sqlserver`](../deploy/compose/sqlserver): the SQL Server transport, with Hikyaku's tables in the transport's database.
- [`azure-service-bus`](../deploy/compose/azure-service-bus): Azure Service Bus, with a PostgreSQL database.

The broker belongs to the ServiceControl deployment, so none of them start one. To use one:

```shell
cd deploy/compose/rabbitmq
cp .env.example .env              # then edit it
mkdir secrets                     # then create the files secrets.example lists
docker compose up -d
```

`HIKYAKU_IMAGE` in `.env` names the image to run, and pins its version.

## Upgrading

Stop Hikyaku, start the new image with `--setup` (the examples do this on every start), then start it normally. With the compose examples, change the version in `HIKYAKU_IMAGE` and run `docker compose up -d`. Setup applies new schema scripts; until it runs, the health report says scripts are pending.

## Running one instance

Run a single instance of each deployment. A second instance with the same settings would compete for the same queue and share the database, and it isn't safe:

- **Rules:** each instance caches the rules in memory and refreshes them only when its own API changes one. The other instance keeps delivering with the old rules until it restarts.
- **Secrets:** each instance with its own `/keys` volume creates its own key ring, and can't decrypt the destinations saved through the other. Their deliveries fail.

Duplicate detection, the outbox and the rate limits would hold, since they live in the database, but the two problems above make scale-out unsupported in v1 (design sections 1 and 9). During an upgrade, stop the old instance before starting the new one.

### Several deployments on one database server

Separate deployments, for example one per ServiceControl instance, can share a database server, or even a database. Give each its own:

- `HIKYAKU_DATABASE_SCHEMA`: Hikyaku's tables and the outbox both go in this schema.
- `HIKYAKU_ENDPOINTNAME` and `HIKYAKU_ERRORQUEUE`, when they share a broker: the input and error queue names.
- `/keys` volume.

## Decommissioning

1. Stop Hikyaku.
2. Run the image once with `--unsubscribe` and the same settings. ServiceControl's events stop reaching Hikyaku's queue.
3. Delete Hikyaku's queue, its error queue (`hikyaku.error` by default) and its database schema.
