# 0021 — Run integration events over RabbitMQ with per-module endpoints and a broker-backed inbox

- **Status:** Proposed
- **Date:** 2026-12-10
- **ARB ticket:** TO BE CREATED
- **Authors:** Devin (AB-501 implementation)
- **Owning team:** Booking Platform Engineering
- **Related ADRs:** [0002](0002-inter-service-communication.md), [0003](0003-data-ownership-and-cutover.md), [0013](0013-per-service-database-and-outbox-isolation.md)

## Context

[ADR 0002](0002-inter-service-communication.md) chose RabbitMQ via MassTransit for integration events, but the monolith still selected `TransportType.InMemory`, so `UserCreated` never left the process and an extracted host could not receive it. Consumers were registered by scanning every loaded assembly, which gives a host no control over which queues it binds, and the inbox filter (`ConsumeFilter<T>`) was never registered. RabbitMQ is already provisioned in Docker Compose and Aspire.

ARB triggers: **T4** (the Identity → Passenger contract becomes a broker topology shared between hosts), **T6** (the application now opens AMQP connections to a broker, a new network path), and **T8** (shared transport configuration and inbox routing used by modules and extracted hosts). Not triggered: T1, T2, T3 (RabbitMQ, MassTransit and the per-module PostgreSQL stores already exist), T5, T7, T9.

## Decision

We will select the MassTransit transport from `MassTransitOptions:Transport` (default `RabbitMq`; `InMemory` stays available for tests), register consumers per module through `MessagingModule` so each consumer binds a stable queue named `{module}-{consumer}` (for example `passenger-register-new-user-handler`), and register the inbox filter on every receive endpoint behind the retry filter. The outbox keeps publishing through `IPublishEndpoint` and now uses the outbox row id as the broker `MessageId`; the inbox key is derived from `(MessageId, receive endpoint)` so redeliveries are skipped per endpoint. `Modules:<Module>:BackgroundProcessingEnabled=false` stops a host from binding that module's consumers, so only the owning process consumes ([ADR 0003](0003-data-ownership-and-cutover.md)).

## Alternatives considered

| Option | Why rejected |
| --- | --- |
| Do nothing (in-memory transport) | Events cannot cross process boundaries, which blocks every service extraction. |
| Keep scanning all loaded assemblies with default endpoint names | Queue names are derived from consumer type names only, so two modules with similarly named consumers collide and a host cannot opt out of a module's queues. |
| MassTransit's EF Core transactional outbox/inbox | Replaces the existing `PersistMessageProcessor` tables and the background worker that ADR 0003 relies on; out of scope for this ticket. |
| Kafka or another broker | ADR 0002 already selected RabbitMQ, which is provisioned in every environment. |

## Architecture

```mermaid
C4Container
    title RabbitMQ delivery between Identity and Passenger (AB-501)
    System_Boundary(booking, "Booking") {
        Container(monolith, "API host", ".NET 10 / MassTransit", "Identity outbox publisher and Passenger consumer with inbox filter")
        ContainerDb(identityDb, "Identity database", "PostgreSQL", "Identity data and persist_message outbox")
        ContainerDb(passengerDb, "Passenger database", "PostgreSQL", "Passenger data and persist_message inbox")
        Container(broker, "RabbitMQ", "AMQP", "Routes UserCreated to passenger-register-new-user-handler; failed deliveries go to its _error queue")
    }
    Rel(monolith, identityDb, "Reads pending outbox rows and records delivery", "PostgreSQL / identity_user")
    Rel(monolith, broker, "Publishes UserCreated and consumes the Passenger queue", "AMQP 5672 / broker username and password")
    Rel(monolith, passengerDb, "Records inbox deliveries and Passenger data", "PostgreSQL / passenger_user")
```

## NFRs

- Delivery: at-least-once from the outbox, deduplicated per endpoint by the inbox. Passenger onboarding is eventually consistent; latency is bounded by `PersistMessageOptions:Interval` (30 s by default).
- Retry: 3 exponential retries (200 ms initial), then the message moves to `<queue>_error`; `ValidationException` is not retried.
- Availability SLO, p95 delivery latency, broker RPO/RTO, peak load and retention: TBD — owner to confirm before ARB.
- Scaling: one consuming replica per module while background processing is enabled (outbox pollers have no row locking).

## Security & compliance

- Data: `UserCreated` carries name and passport number (PII) on the broker. Broker storage encryption and retention: TBD — owner to confirm before ARB.
- Transport: AMQP without TLS in local Docker/Aspire. Production TLS and per-service broker credentials: TBD — owner to confirm before ARB.
- Secrets: broker credentials come from `RabbitMqOptions` or the Aspire `ConnectionStrings:rabbitmq`; the `guest` defaults are for local development only.
- Authorization, audit and residency: per-service broker permissions, audit retention and production region are TBD — owner to confirm before ARB. Existing application logs record delivery failures and skipped redeliveries.
- Policy: no new cloud resource type or region is introduced by this change.
- gRPC stays unauthenticated per ADR 0002; this ADR adds no authentication.

## Cost

Local and CI deployments reuse the existing RabbitMQ container: $0 incremental recurring cloud spend. Production sizing and monthly estimate: TBD — owner to confirm before ARB.

## Operations

- On-call rotation, runbook and alert thresholds: TBD — Booking Platform Engineering to confirm before ARB.
- Monitor `_error` queues, inbox rows left `InProgress`, and queue depth.
- Rollback: set `MassTransitOptions:Transport=InMemory` on the monolith (single process only); queued broker messages stay in RabbitMQ until a consumer is started again.
- Cutover: provision a new Passenger service database per ADR 0003, disable Passenger background processing in the monolith and enable it in only one Passenger service replica.

## Policy exceptions requested

None.

## Consequences

- Stable queue names allow a consumer to move from the monolith to its service host without a topology rename.
- The broker becomes part of startup readiness; inbox deduplication is not an atomic claim for concurrent deliveries.
- The final AB-488 merge to `main` waits on ARB; integration on `devin/ab-488-v4` can proceed.

## Open questions

- Production broker topology (cluster/quorum queues), TLS and credentials per service.
- Availability, p95 latency, peak load, retention, RPO/RTO, production cost and operational thresholds above.
