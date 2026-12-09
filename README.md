# Hikyaku

Hikyaku (飛脚, the Edo-period courier) forwards [ServiceControl integration events](https://docs.particular.net/servicecontrol/contracts) to external services such as Zapier or generic webhooks.

It runs as an NServiceBus endpoint on the same transport as ServiceControl and subscribes to the events ServiceControl publishes: failed messages, heartbeats, custom checks, and the archive, retry and resolve events. Administrators use a web UI to choose which events go to which destination.

## Status

Beta: 1.0.0 is close, and the [releases](https://github.com/mauroservienti/Hikyaku/releases) are for trying it out. The endpoint runs on RabbitMQ, Azure Service Bus or SQL Server (and the Learning transport, for development), configured with the same transport type and connection string as ServiceControl. It receives ServiceControl events, skips re-sent duplicates and delivers them to webhook and Zapier destinations. Destinations and rules are managed in the web UI, or through the configuration API under `/api`; the UI also shows the health report, the delivery log, the error queue and the audit log. See [docs/deployment.md](docs/deployment.md) to run it, and [docs/design.md](docs/design.md) for the design.

Feedback and bug reports are welcome in the [issues](https://github.com/mauroservienti/Hikyaku/issues). To report a vulnerability, see [SECURITY.md](SECURITY.md).

## Local development

Requirements: the .NET 10 SDK and Docker, plus Node.js 26 for the UI.

1. Start PostgreSQL:

   ```shell
   docker compose -f docker-compose.dev.yml up -d
   ```

2. Run Hikyaku on the Learning transport. The `Hikyaku (Learning + PostgreSQL)` launch profile sets the variables below and uses `--setup-and-run`, which creates the schema, the outbox table and the queues before starting:

   ```shell
   HIKYAKU_TRANSPORTTYPE=LearningTransport \
   HIKYAKU_INCLUDELEARNINGTRANSPORT=true \
   HIKYAKU_AUTHENTICATION_ENABLED=false \
   HIKYAKU_STORAGETYPE=PostgreSQL \
   HIKYAKU_DATABASE_CONNECTIONSTRING="Host=localhost;Database=hikyaku;Username=hikyaku;Password=hikyaku" \
   dotnet run --project src/Hikyaku -- --setup-and-run
   ```

   `HIKYAKU_AUTHENTICATION_ENABLED=false` opens the configuration API under `/api` to anyone, for development. With authentication enabled, the default, Hikyaku reads the identity provider from ServiceControl at startup: set `HIKYAKU_SERVICECONTROL_URL` to the primary instance, and the API accepts the same access tokens as ServiceControl. To use another identity provider, set `HIKYAKU_AUTHENTICATION_SOURCE=Explicit`, `HIKYAKU_AUTHENTICATION_AUTHORITY` and `HIKYAKU_AUTHENTICATION_AUDIENCE`. Every signed-in user is an admin unless `HIKYAKU_AUTHENTICATION_ROLEBASEDAUTHORIZATIONENABLED=true`, which reads ServiceControl's `reader`, `writer` and `admin` roles from the `HIKYAKU_AUTHENTICATION_ROLESCLAIM` claim (`roles` by default).

   To use SQL Server instead, start it, create the database once, and use the `Hikyaku (Learning + SQL Server)` launch profile, or set `HIKYAKU_STORAGETYPE=SQLServer` and its connection string:

   ```shell
   docker compose -f docker-compose.dev.yml --profile sqlserver up -d
   docker compose -f docker-compose.dev.yml exec sqlserver /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P Hikyaku_dev1 -Q "CREATE DATABASE hikyaku"
   ```

3. Add a destination and a rule through the API. URLs must use HTTPS and must not resolve to private addresses, in development too. To try a webhook receiver on your machine, also set `HIKYAKU_OUTBOUND_ALLOWHTTP=true`, `HIKYAKU_OUTBOUND_ALLOWEDNETWORKS_0=127.0.0.0/8` and `HIKYAKU_OUTBOUND_ALLOWEDNETWORKS_1=::1/128`:

   ```shell
   curl -s localhost:5080/api/destinations -H 'Content-Type: application/json' \
     -d '{"name":"Ops","type":"Zapier","url":"https://hooks.zapier.com/hooks/catch/123/abc/"}'
   curl -s localhost:5080/api/rules -H 'Content-Type: application/json' \
     -d '{"destinationId":"<id from the first call>","eventTypes":["MessageFailed","HeartbeatStopped"]}'
   ```

4. Publish sample ServiceControl events:

   ```shell
   dotnet run --project tools/Hikyaku.DevPublisher -- all
   dotnet run --project tools/Hikyaku.DevPublisher -- MessageFailed 5
   ```

   Events published in one run share their timestamps, so a count above 1 simulates ServiceControl re-sending a batch: Hikyaku notifies the first copy and skips the rest. A new run produces newer events.

Both use the `.learningtransport` folder at the repository root. To receive real events instead, point a ServiceControl instance running on the Learning transport at the same folder.

### UI

The UI is a Vue 3 + TypeScript app in `src/ui`. While Hikyaku runs on port 5080, start the Vite dev server, which proxies `/api` to it:

```shell
cd src/ui
npm ci
npm run dev
```

`dotnet publish src/Hikyaku` builds the UI and publishes it as `wwwroot`, where Hikyaku serves it. Building or running the host alone doesn't need Node.js.

## Tests

```shell
dotnet test Hikyaku.slnx
```

The storage, API and acceptance tests start PostgreSQL and SQL Server in Docker with Testcontainers, so Docker must be running, and run against both engines. The acceptance tests run the built Hikyaku application as a separate process, configured through `HIKYAKU_` environment variables, and check what it delivers to a stub webhook receiver. They also run Hikyaku on RabbitMQ, the SQL Server transport, and Azure Service Bus through its emulator. The emulator needs host port 5300 free, because the Azure SDK always manages entities through it.

The UI has its own checks:

```shell
cd src/ui
npm run typecheck
npm test
```

## Planned v1 scope

- Storage: SQL Server or PostgreSQL, with the NServiceBus outbox.
- Sign-in: OIDC, reusing the ServiceControl and ServicePulse setup and roles.
- Destinations: Zapier and generic webhooks, with per-destination rate limits.

## License

Hikyaku is licensed under the [Apache License 2.0](LICENSE).

Hikyaku is an NServiceBus endpoint, and NServiceBus and its transports are licensed by Particular Software under their own terms: running Hikyaku needs an NServiceBus license, like any other endpoint. See [Before you start](docs/deployment.md#before-you-start) in the deployment guide.
