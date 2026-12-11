# 0027 — AB-488 microservices migration scaffolding

- **Status:** Proposed
- **Date:** 2026-12-11
- **ARB ticket:** TO BE CREATED
- **Related ADRs:** [0001](0001-service-boundaries-and-strangler-migration.md), [0002](0002-inter-service-communication.md), [0003](0003-data-ownership-and-cutover.md), [0012](0012-standalone-kubernetes-deployment.md), [0025](0025-cutover-rollback-and-monolith-decommission.md), [0026](0026-versioned-integration-event-package.md)

## Context

Identity, Flight, Passenger and Booking ship from one .NET modular monolith. AB-488 creates the means to deploy and cut over each bounded context without requiring a simultaneous production migration. ARB review is required for independent services and a new gateway (T1), independently owned data stores (T2), new runtime dependencies including YARP (T3), new network and token-discovery boundaries (T6) and cross-domain integration (T8).

## Decision

We will package the four standalone hosts and YARP gateway independently, retain the monolith for controlled coexistence, and transfer routes, data and background-processing ownership in reversible waves. Each extracted host owns new stores; it does not connect to the monolith's databases. HTTP clients use the gateway and a stable Identity issuer, Booking uses private Flight and Passenger gRPC, and RabbitMQ carries versioned integration events. The integration branch supports verification; merge to main waits on ARB approval and is not a production cutover.

## Alternatives considered

| Alternative | Why rejected |
| --- | --- |
| Do nothing and retain the monolith as the only deployable | Preserves the current operational model but provides no independent deployment or reversible route handover. |
| Replace the monolith in one deployment | Couples auth, persistence and data migration to a single high-risk cutover and makes rollback harder. |
| Let both deployments share the legacy stores and process messages | Couples service schemas and permits duplicate work with pollers that do not lock rows and Booking's single-consumer subscription. |

## Architecture

```mermaid
C4Container
    title AB-488 target topology and coexistence
    Person(client, "Booking client")
    System_Boundary(platform, "Booking platform") {
        Container(gateway, "Gateway", "YARP", "Single client ingress")
        Container(monolith, "Modular monolith", "ASP.NET Core", "Legacy routes during migration")
        Container(identity, "Identity", "Duende IdentityServer", "OIDC issuer and user registration")
        Container(flight, "Flight", "ASP.NET Core", "Catalog and seat inventory")
        Container(passenger, "Passenger", "ASP.NET Core", "Passenger profiles")
        Container(booking, "Booking", "ASP.NET Core", "Reservations")
        ContainerQueue(broker, "RabbitMQ", "AMQP", "Versioned integration events")
        ContainerDb(pg, "Service-owned relational databases", "PostgreSQL", "Identity, Flight, Passenger and Booking outbox; separate databases and roles")
        ContainerDb(mongo, "Service-owned read stores", "MongoDB", "Flight, Passenger and Booking projections")
        ContainerDb(events, "Booking event store", "EventStoreDB", "Reservation events")
        ContainerDb(keys, "Identity key material", "Durable volume", "Signing key and Data Protection keys")
        Container(otel, "Telemetry", "OpenTelemetry and Grafana stack", "Diagnostics")
    }
    Rel(client, gateway, "HTTP(S) / OIDC and JWT bearer")
    Rel(gateway, monolith, "HTTP / JWT bearer (legacy routes)")
    Rel(gateway, identity, "HTTP / OIDC, JWKS, JWT bearer for API")
    Rel(gateway, flight, "HTTP / JWT bearer")
    Rel(gateway, passenger, "HTTP / JWT bearer")
    Rel(gateway, booking, "HTTP / JWT bearer")
    Rel(booking, flight, "Private gRPC / no service authentication")
    Rel(booking, passenger, "Private gRPC / no service authentication")
    Rel(identity, broker, "AMQP / broker credentials, UserCreated")
    Rel(passenger, broker, "AMQP / broker credentials, UserCreated consumer")
    Rel(flight, broker, "AMQP / broker credentials, flight integration events")
    Rel(booking, broker, "AMQP / broker credentials, BookingCreated")
    Rel(identity, pg, "PostgreSQL / Identity role")
    Rel(flight, pg, "PostgreSQL / Flight role")
    Rel(passenger, pg, "PostgreSQL / Passenger role")
    Rel(booking, pg, "PostgreSQL / Booking outbox role")
    Rel(flight, mongo, "MongoDB wire protocol / production credentials TBD")
    Rel(passenger, mongo, "MongoDB wire protocol / production credentials TBD")
    Rel(booking, mongo, "MongoDB wire protocol / production credentials TBD")
    Rel(booking, events, "ESDB gRPC / production credentials and TLS TBD")
    Rel(identity, keys, "Filesystem / deployment permissions")
    Rel(monolith, keys, "Filesystem / same key material during Identity handover")
    Rel(gateway, otel, "OTLP / production collector credentials TBD")
    Rel(identity, otel, "OTLP / production collector credentials TBD")
    Rel(flight, otel, "OTLP / production collector credentials TBD")
    Rel(passenger, otel, "OTLP / production collector credentials TBD")
    Rel(booking, otel, "OTLP / production collector credentials TBD")
```

## Non-functional requirements

| Requirement | Target or implementation |
| --- | --- |
| Availability SLO and p95 latency | TBD — owners to confirm before ARB; validate readiness and monitor per-service error and latency signals during rollout. |
| Recovery (RPO and RTO) | TBD — owners to confirm before ARB; rehearse backfill, write reconciliation and route rollback. |
| Peak load | TBD — owners to confirm before ARB from service latency and queue measurements. |
| Scaling model | At most one worker-enabled replica per module across deployments. Stateless replicas must disable module background processing before scaling. |

## Security & compliance

Identity and Passenger handle PII; bookings may also contain PII. Production store encryption, transport encryption, audit logging, retention and residency must be confirmed before ARB. The gateway is the public ingress; the APIs retain JWT validation against the stable issuer. Private gRPC remains unauthenticated by design and service authentication is an ARB follow-up, not a requirement for this integration branch. Use restricted per-service database roles and deployment-managed credentials in production; Compose credentials and cleartext local transports are for development only. Provision a shared signing key and Data Protection keys with the same application name before cutting Identity over.

## Cost

Monthly cost is TBD — owners to estimate before ARB from host sizing and replica counts, database and broker capacity, retention, telemetry and the temporary overlap with the monolith. No production capacity or pricing assumptions have been approved.

## Operations

Owning teams and on-call rotations are TBD — confirm before ARB. Follow the [cutover and rollback runbook](../runbooks/microservices-cutover-and-rollback.md) for dark launch, route flips, worker handover and rollback; use the [per-service dashboards](../../deployments/configs/dashboards.md) to monitor errors, latency and message processing. Aspire, Compose and the Helm chart are scaffolding; they do not authorize production deployment.

## Policy exceptions requested

None in this scaffolding ADR. ARB must review the production network and service authentication design before deployment; record any exception separately if required.

## Open questions for ARB

- Confirm service owners, on-call rotations, production topology, and SLO, latency, peak load and recovery targets.
- Confirm production transport and secret delivery, service-to-service authentication, PII audit and retention requirements, and cost.
