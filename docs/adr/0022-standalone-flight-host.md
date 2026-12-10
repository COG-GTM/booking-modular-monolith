# 0022 — Run Flight in a standalone host

- **Status:** Proposed
- **Date:** 2026-12-10
- **Jira:** AB-502 (epic AB-488)
- **ARB ticket:** TO BE CREATED
- **Authors:** AB-502 contributors
- **Owning team:** Booking system maintainers; production Flight owner TBD
- **Related ADRs:** [0001](0001-service-boundaries-and-strangler-migration.md), [0002](0002-inter-service-communication.md), [0003](0003-data-ownership-and-cutover.md), [0013](0013-per-service-database-and-outbox-isolation.md), [0015](0015-shared-grpc-contracts-and-discovery.md), [0026](0026-versioned-integration-event-package.md)

## Context

Flight cannot be deployed independently while only the monolith composes its endpoints and persistence. The new host must not read or write the monolith's Flight stores or compete for its background work. ARB triggers: **T1** (new deployable service), **T2** (new Postgres and Mongo stores), **T6** (standalone JWT validation boundary and network-accessible private gRPC listener), **T8** (service extraction and switch to RabbitMQ for the host).

## Decision

We will compose the existing Flight module in a standalone, opt-in .NET 10 host using its v1 shared gRPC contract and JWT-protected HTTP routes. The host migrates and seeds `flight_service` and `flight_service_read`, processes its own typed outbox, and publishes the existing message contracts via RabbitMQ. The monolith stays the default ingress target and background worker in Compose. Routing and background ownership switch only as part of a coordinated cutover.

## Alternatives considered

| Alternative | Why rejected |
| --- | --- |
| Do nothing and keep Flight inside the monolith | Does not allow independent deployment. |
| Run the new binary against the monolith's Flight stores | Breaks private data ownership and allows both pollers to compete without row locking. |
| Fork Flight endpoints and message contracts for the new host | Allows contract drift during the strangler migration. |

## Architecture

```mermaid
C4Container
    title Standalone Flight boundaries
    Container(gateway, "Booking Gateway", "YARP", "Routes Flight HTTP after cutover")
    Container(booking, "Booking", ".NET", "Calls the shared Flight v1 contract")
    Container(identity, "Identity", "Duende", "Provides OIDC discovery and signs tokens")
    Container(flight, "Flight Host", ".NET", "REST, gRPC, Flight module and typed outbox worker")
    ContainerDb(pg, "flight_service", "PostgreSQL", "Flight writes and persist_message")
    ContainerDb(mongo, "flight_service_read", "MongoDB", "Flight read projections")
    ContainerQueue(rabbit, "RabbitMQ", "AMQP", "Existing versioned integration events")
    Rel(gateway, flight, "HTTP + Identity JWT")
    Rel(booking, flight, "Internal HTTP/2 gRPC, no application auth")
    Rel(flight, identity, "OIDC discovery/JWKS, issuer and audience validation")
    Rel(flight, pg, "Postgres wire protocol, restricted Flight role")
    Rel(flight, mongo, "MongoDB wire protocol, Flight read database")
    Rel(flight, rabbit, "AMQP, broker credentials")
```

## Non-functional requirements

| Requirement | Target |
| --- | --- |
| Availability SLO and p95 latency | TBD — owner to confirm before ARB. HTTP and gRPC expose readiness checks. |
| RPO / RTO | TBD — owner to confirm before ARB. Back up the write database and its co-located outbox together. |
| Expected peak throughput | TBD — owner to confirm before ARB. |
| Scaling | One active background worker; no outbox row locking. |

## Security and compliance

Flight stores schedules, fleet, airport, and seat inventory; formal classification and residency are TBD before ARB. The local stack uses development credentials and cleartext private transport. Production needs scoped database/broker credentials from secret storage, encryption at rest and in transit, internal-only gRPC routing, and an audit/retention plan. REST retains Identity JWT validation; service-to-service authentication is an ARB follow-up, not part of this scaffold.

## Cost

TBD — owner to confirm before ARB. Estimate one additional Flight process, Postgres and Mongo footprint, broker traffic, and telemetry retention once production sizing and placement are known.

## Operations

Booking maintainers own the [local runbook](../../src/Modules/Flight/Host/README.md); production on-call, dashboards and alerts are TBD before ARB. Use HTTP liveness/readiness, named gRPC health, and Flight OpenTelemetry metrics. Roll back routing and background ownership together. Reconcile writes accepted after switching to the host before restoring the monolith as writer.

## Policy exceptions requested

None for this local scaffold. Confirm internal gRPC transport and authentication requirements before main.

## Open questions

Confirm production SLOs, sizing, backup targets, data classification/residency, transport/authentication, audit retention, and team/on-call ownership before ARB approval.
