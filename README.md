# Hikyaku

Hikyaku (飛脚, the Edo-period courier) forwards [ServiceControl integration events](https://docs.particular.net/servicecontrol/contracts) to external services such as Zapier or generic webhooks.

It runs as an NServiceBus endpoint on the same transport as ServiceControl and subscribes to the events ServiceControl publishes: failed messages, heartbeats, custom checks, and the archive, retry and resolve events. Administrators use a web UI to choose which events go to which destination.

## Status

Early development: the endpoint receives ServiceControl events, skips re-sent duplicates and delivers them to webhook and Zapier destinations. Destinations can only be added directly in the database until the configuration API exists. See [docs/design.md](docs/design.md) for the design and milestones.

## Local development

Requirements: the .NET 10 SDK and Docker.

1. Start PostgreSQL:

   ```shell
   docker compose -f docker-compose.dev.yml up -d
   ```

2. Run Hikyaku on the Learning transport. The `Hikyaku (Learning + PostgreSQL)` launch profile sets the variables below and uses `--setup-and-run`, which creates the schema, the outbox table and the queues before starting:

   ```shell
   HIKYAKU_TRANSPORTTYPE=LearningTransport \
   HIKYAKU_INCLUDELEARNINGTRANSPORT=true \
   HIKYAKU_STORAGETYPE=PostgreSQL \
   HIKYAKU_DATABASE_CONNECTIONSTRING="Host=localhost;Database=hikyaku;Username=hikyaku;Password=hikyaku" \
   dotnet run --project src/Hikyaku -- --setup-and-run
   ```

3. Publish sample ServiceControl events:

   ```shell
   dotnet run --project tools/Hikyaku.DevPublisher -- all
   dotnet run --project tools/Hikyaku.DevPublisher -- MessageFailed 5
   ```

   Events published in one run share their timestamps, so a count above 1 simulates ServiceControl re-sending a batch: Hikyaku notifies the first copy and skips the rest. A new run produces newer events.

Both use the `.learningtransport` folder at the repository root. To receive real events instead, point a ServiceControl instance running on the Learning transport at the same folder.

## Tests

```shell
dotnet test Hikyaku.slnx
```

The storage and acceptance tests start PostgreSQL in Docker with Testcontainers, so Docker must be running. The acceptance tests run the built Hikyaku application as a separate process, configured through `HIKYAKU_` environment variables, and check what it delivers to a stub webhook receiver.

## Planned v1 scope

- Transports: Learning (development only), RabbitMQ, Azure Service Bus, SQL Server, configured with the same settings ServiceControl uses.
- Storage: SQL Server or PostgreSQL, with the NServiceBus outbox.
- Sign-in: OIDC, reusing the ServiceControl and ServicePulse setup and roles.
- Destinations: Zapier and generic webhooks, with per-destination rate limits.
