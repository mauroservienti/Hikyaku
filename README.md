# Hikyaku

Hikyaku (飛脚, the Edo-period courier) forwards [ServiceControl integration events](https://docs.particular.net/servicecontrol/contracts) to external services such as Zapier or generic webhooks.

It runs as an NServiceBus endpoint on the same transport as ServiceControl and subscribes to the events ServiceControl publishes: failed messages, heartbeats, custom checks, and the archive, retry and resolve events. Administrators use a web UI to choose which events go to which destination.

## Status

Design phase. Nothing is built yet. See [docs/design.md](docs/design.md).

## Planned v1 scope

- Transports: Learning (development only), RabbitMQ, Azure Service Bus, SQL Server, configured with the same settings ServiceControl uses.
- Storage: SQL Server or PostgreSQL, with the NServiceBus outbox.
- Sign-in: OIDC, reusing the ServiceControl and ServicePulse setup and roles.
- Destinations: Zapier and generic webhooks, with per-destination rate limits.
