# 0021 — Run integration events over RabbitMQ with per-module endpoints and a broker-backed inbox

**Status:** Proposed — ARB ticket: TO BE CREATED

**Date:** 2026-12-10 · **Jira:** AB-501

## Context

[ADR 0002](0002-inter-service-communication.md) chose RabbitMQ via MassTransit for integration events, but the monolith still selected `TransportType.InMemory`, so `UserCreated` never left the process and an extracted host could not receive it. Consumers were registered by scanning every loaded assembly, which gives a host no control over which queues it binds, and the inbox filter (`ConsumeFilter<T>`) was never registered. RabbitMQ is already provisioned in Docker Compose and Aspire.

ARB triggers: **T4** (the Identity → Passenger contract becomes a broker topology shared between hosts) and **T6** (the application now opens AMQP connections to a broker, a new network path). Not triggered: T1, T2, T3 (RabbitMQ and MassTransit are already dependencies), T5, T7, T8, T9.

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
flowchart LR
    subgraph Monolith["Api host (monolith)"]
        ID[Identity module] -->|EF Core| OB[(persist_message outbox/inbox)]
        OB -->|PersistMessageBackgroundService| PUB[IPublishEndpoint]
        IN[ConsumeFilter inbox] --> RNU[Passenger RegisterNewUserHandler]
        IN -->|EF Core| OB
    end
    PUB -->|AMQP 5672, user/password| EX{{"exchange BuildingBlocks.Contracts.EventBus.Messages:UserCreated"}}
    EX --> Q[["queue passenger-register-new-user-handler"]]
    Q -->|AMQP| IN
    Q -. after 3 retries .-> ERR[["passenger-register-new-user-handler_error"]]
    Q -. later .-> PH["Passenger service host (Modules:Passenger:BackgroundProcessingEnabled=true)"]
```

## NFRs

- Delivery: at-least-once from the outbox, deduplicated per endpoint by the inbox. Passenger onboarding is eventually consistent; latency is bounded by `PersistMessageOptions:Interval` (30 s by default).
- Retry: 3 exponential retries (200 ms initial), then the message moves to `<queue>_error`; `ValidationException` is not retried.
- Availability SLO, broker RPO/RTO and peak load: TBD — owner to confirm before ARB.
- Scaling: one consuming replica per module while background processing is enabled (outbox pollers have no row locking).

## Security & compliance

- Data: `UserCreated` carries name and passport number (PII) on the broker. Broker storage encryption and retention: TBD — owner to confirm before ARB.
- Transport: AMQP without TLS in local Docker/Aspire. Production TLS and per-service broker credentials: TBD — owner to confirm before ARB.
- Secrets: broker credentials come from `RabbitMqOptions` or the Aspire `ConnectionStrings:rabbitmq`; the `guest` defaults are for local development only.
- gRPC stays unauthenticated per ADR 0002; this ADR adds no authentication.

## Cost

No new resource: RabbitMQ is already provisioned. Production broker sizing: TBD — owner to confirm before ARB.

## Operations

- Owner and on-call: TBD — owner to confirm before ARB.
- Monitor `_error` queues, inbox rows left `InProgress`, and queue depth.
- Rollback: set `MassTransitOptions:Transport=InMemory` on the monolith (single process only); queued broker messages stay in RabbitMQ until a consumer is started again.

## Policy exceptions requested

None.

## Open questions

- Production broker topology (cluster/quorum queues), TLS and credentials per service.
- Availability, RPO/RTO and ownership numbers above.
