# 0018 — Orchestrate extracted services with Aspire

- **Status:** Proposed
- **Date:** 2026-12-10
- **Jira:** AB-497 (epic AB-488)
- **ARB ticket:** TO BE CREATED
- **Owning team:** Booking system maintainers
- **Related ADRs:** [0003](0003-data-ownership-and-cutover.md), [0010](0010-yarp-api-gateway-single-ingress.md), [0013](0013-per-service-database-and-outbox-isolation.md), [0015](0015-shared-grpc-contracts-and-discovery.md)

## Context

The old Aspire topology resolved all module calls inside one API process. Local development needs to exercise the independently deployable hosts, network boundaries, and per-service stores before production cutover. **ARB trigger T6:** gateway ingress and Identity issuer/metadata addressing change in the local topology; Booking uses dedicated internal cleartext HTTP/2 endpoints instead of in-process hosting.

## Decision

We will make the gateway and four extracted hosts the default Aspire topology. Aspire injects the allocated HTTP addresses for YARP and OIDC and provides named gRPC endpoints to Booking's discovery client. Each service references its own PostgreSQL database and only the other resources it uses. An opt-in monolith mode starts the gateway and original API instead of any split host, keeping background ownership exclusive without changing the standalone monolith defaults.

## Alternatives considered

| Alternative | Why rejected |
| --- | --- |
| Do nothing and retain the monolith as the only local Aspire topology | Cannot exercise independent host readiness and real gRPC calls in the default dev workflow. |
| Always start both modes and repoint the gateway | Creates competing consumers or needs cutover switches; fresh service stores don't represent migrated data. |
| Configure downstream localhost ports manually | Adds port conflicts and makes the local topology fragile and unlike production. |

## Architecture

```mermaid
flowchart LR
    Client -->|HTTP / OIDC and bearer JWT| Gateway
    Gateway -->|HTTP / OIDC or bearer JWT| Identity
    Gateway -->|HTTP / bearer JWT| Flight
    Gateway -->|HTTP / bearer JWT| Passenger
    Gateway -->|HTTP / bearer JWT| Booking
    Booking -->|h2c gRPC / no app auth| Flight
    Booking -->|h2c gRPC / no app auth| Passenger
    Identity -->|SQL / local credentials| ID[(identity_service)]
    Flight -->|SQL / local credentials| FD[(flight_service)]
    Passenger -->|SQL / local credentials| PD[(passenger_service)]
    Booking -->|SQL / local credentials| BD[(booking_service_outbox)]
    Flight -->|Mongo protocol / local credentials| Mongo[(Mongo: isolated read databases)]
    Passenger -->|Mongo protocol / local credentials| Mongo
    Booking -->|Mongo protocol / local credentials| Mongo
    Booking -->|gRPC / local insecure mode| ES[(Booking EventStoreDB)]
    Identity & Flight & Passenger & Booking -->|AMQP / local credentials| Broker[RabbitMQ]
    Gateway & Identity & Flight & Passenger & Booking -->|OTLP / local only| Observability[Collector and Aspire dashboard]
```

## Non-functional requirements

Availability, p95 latency, peak load, RPO and RTO for production are **TBD — owners to confirm before ARB**. Local mode runs one instance of each host and does not model high availability. Keep one active worker replica for outbox polling and Booking's EventStoreDB subscription until their concurrency constraints change.

## Security & compliance

Use demo data only in Aspire. Passenger profiles are personal data in production; local HTTP/h2c, unencrypted local volumes, and development credentials aren't production controls. The gateway and REST hosts require the existing scoped bearer tokens; service-to-service app authentication remains an ARB follow-up. The single active Identity authority issues/signs tokens for the entire split topology; sharing key material across modes is not a migration strategy. Production TLS, secrets and key rotation, encryption at rest, audit/redaction and residency remain for ARB confirmation.

## Cost

No recurring cloud cost is introduced. Developers run the existing backing-resource containers plus four local .NET processes. Production sizing and costs are outside this ADR.

## Operations

See [local run instructions](../../README.md#aspire). The Aspire dashboard checks each service's HTTP health, including Booking's upstream readiness, and displays telemetry beside the existing collector stack. To return to the monolith for development, stop the split run and set `Topology__UseMonolith=true`; do not copy service stores or assume existing tokens are valid across topologies. Production on-call ownership, alarms and cutover runbook remain **TBD — owners to confirm before ARB**.

## Policy exceptions requested

None. The PR into the epic integration branch can proceed; merging the epic to main waits on ARB sign-off.
