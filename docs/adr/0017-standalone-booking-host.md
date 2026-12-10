# ADR 0017: Standalone Booking host and isolated stores

- Status: Proposed
- Date: 2026-12-10
- Ticket: AB-496
- ARB ticket: TO BE CREATED; merge to main waits on ARB
- Related: [ADR 0001](0001-service-boundaries-and-strangler-migration.md), [ADR 0003](0003-data-ownership-and-cutover.md), [ADR 0013](0013-per-service-database-and-outbox-isolation.md), [ADR 0015](0015-shared-grpc-contracts-and-discovery.md)

## Context

Booking needs an independent deployment without removing its monolith implementation. It depends on Flight and Passenger and must preserve API authorization, EventStoreDB stream formats and integration event identity. The new process (T1), independent stores (T2), interprocess dependency on Flight and Passenger (T4), and internal network boundary (T6) require ARB review.

## Decision

We will compose the same Booking module in a standalone ASP.NET Core host. The host uses a dedicated EventStoreDB instance, a separate MongoDB read database, and a separate PostgreSQL outbox. It connects to Flight and Passenger over the existing discovered gRPC clients and publishes the same integration event contract over RabbitMQ. The gateway can route Booking to the new host without changing public paths or token requirements. The Compose overlay is for a fresh local deployment, not migration of existing data.

## Alternatives considered

- **Do nothing:** Keep Booking in the monolith. This avoids operating a new service but cannot validate independent runtime and storage ownership.
- **Share the monolith Booking stores:** This avoids a data copy but couples lifecycle and risks competing projection and outbox workers.

## Architecture

```mermaid
flowchart LR
    Client -->|HTTP bearer token| Gateway
    Gateway -->|HTTP bearer token| Booking[Booking Host]
    Gateway -->|HTTP OIDC and other APIs| Mono[Monolith / Identity]
    Booking -->|HTTP OIDC discovery and JWKS| Mono
    Booking -->|HTTP/2 gRPC, currently unauthenticated| FP[Flight and Passenger]
    Booking -->|gRPC append, read and $all subscription| ES[Private EventStoreDB]
    Booking -->|MongoDB wire protocol, private read model| Mongo[booking_host_read]
    Booking -->|PostgreSQL, dedicated role| PG[booking_host_outbox]
    Booking -->|AMQP, broker credentials| Rabbit[RabbitMQ]
```

## Non-functional requirements

- Availability, latency, expected peak load, RPO and RTO: TBD — owner to confirm before ARB.
- Run one Booking replica while background processing is enabled. The outbox has no row locking and the existing all-stream subscription is single-consumer. Do not enable processing for the same workload in both hosts.
- Readiness checks the dependency path (MongoDB, PostgreSQL, RabbitMQ, EventStoreDB HTTP health, Flight and Passenger gRPC); liveness is independent of dependency failures.

## Security & compliance

The event stream and read model include passenger names and itinerary details; treat both as personal data. Public API calls retain JWT scope validation against Identity; gRPC is unauthenticated and stays on the private network pending the ARB follow-up on service identity. The Compose overlay uses local-only development credentials and plaintext internal links; it is not a production deployment. Production TLS, encryption at rest, secret injection, retention, residency and audit requirements must be confirmed before ARB approval. OpenTelemetry and correlation IDs support diagnostics, not a compliance audit trail.

## Cost

TBD — owner to confirm before ARB with deployment sizing, storage retention and existing MongoDB/RabbitMQ capacity. Incremental components are the Booking process, EventStoreDB instance and PostgreSQL outbox.

## Operations

- Booking module owners are the proposed service owners; production on-call assignment is TBD.
- Use the [Booking Host runbook](../../src/Modules/Booking/Host/README.md) for local operation. Monitor readiness failures, subscription drops, outbox processing errors and gRPC failures; dashboard and alert thresholds are TBD.
- For cutover and rollback, pause writes, change routing and worker ownership, and reconcile streams and outstanding outbox messages before resuming writes. Never point the gateway back at stale monolith data. Migration/backfill and rollback execution are covered by the cutover phase in ADR 0003.

## Policy exceptions requested

None in this scaffold; no cloud infrastructure is provisioned.

## Open questions

- Confirm production availability and latency targets, RPO/RTO, capacity costs, and on-call owner.
- Approve or resolve the temporary unauthenticated internal gRPC boundary and define the production data protection controls.
