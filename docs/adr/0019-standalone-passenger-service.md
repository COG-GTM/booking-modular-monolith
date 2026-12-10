# 0019. Deploy Passenger independently of the monolith

- **Status:** Proposed
- **Date:** 2026-12-10
- **ARB ticket:** TO BE CREATED
- **Authors:** Devin (AB-498 implementation)
- **Owning team:** Booking Platform Engineering
- **Related ADRs:** [0001](0001-service-boundaries-and-strangler-migration.md), [0003](0003-data-ownership-and-cutover.md), [0013](0013-per-service-database-and-outbox-isolation.md), [0015](0015-shared-grpc-contracts-and-discovery.md), [0021](0021-rabbitmq-transport-for-integration-events.md), [0026](0026-versioned-integration-event-package.md)

## Context

Passenger currently runs inside the modular monolith and receives identity creation events over RabbitMQ. To move Passenger independently under AB-488, the new process needs private persistence, a way to take over the existing consumer without changing event contracts, and endpoints that can be routed to it after the data handover.

ARB triggers: T1 (new Passenger deployable), T2 (new SQL and MongoDB stores), and T6 (new HTTP and internal gRPC listeners). The existing Identity-to-Passenger event contract and queue are unchanged.

## Decision

We will compose the existing Passenger module in `Passenger.Host`, using a new PostgreSQL database `passenger_service` with its own role and co-located typed outbox/inbox, and MongoDB database `passenger_service_read`. We will keep the V1 REST and gRPC contracts and the existing `passenger-register-new-user-handler` queue name, moving queue ownership with `Modules:Passenger:BackgroundProcessingEnabled`. We will keep the monolith's routes, code composition, and default processing ownership unchanged.

## Alternatives considered

| Alternative | Pros | Cons | Why rejected |
| --- | --- | --- | --- |
| Do nothing | No new deployment | Passenger cannot deploy or scale independently | Does not meet AB-498 |
| Point both hosts at the monolith stores | No initial backfill | Couples schemas and risks competing writers | Violates the private-store decision in ADR 0003 |
| Fan out to a separate queue for each deployment | Both hosts can receive each event | Both can process the same event and publish independently | This is an ownership transfer, not parallel processing |

## Architecture

```mermaid
C4Container
    title Passenger service after ownership transfer
    System_Boundary(booking, "Booking Platform") {
        Container(gateway, "Gateway", "YARP", "REST ingress after route cutover")
        Container(identity, "Identity module", "ASP.NET Core", "UserCreated publisher and JWT issuer")
        Container(client, "Booking module", ".NET 10", "Passenger lookup client")
        Container(passenger, "Passenger.Host", "ASP.NET Core", "Passenger REST, gRPC, consumer and outbox worker")
        Container(queue, "RabbitMQ", "AMQP", "passenger-register-new-user-handler durable receive queue")
        ContainerDb(pg, "passenger_service", "PostgreSQL", "Write model and typed outbox/inbox")
        ContainerDb(mongo, "passenger_service_read", "MongoDB", "Passenger read model")
        Container(otel, "OpenTelemetry collector", "OTLP", "Optional telemetry export")
    }
    Rel(gateway, passenger, "HTTP / JWT bearer with the existing API scope")
    Rel(passenger, identity, "OIDC discovery and JWKS")
    Rel(client, passenger, "gRPC HTTP/2 / unauthenticated internal traffic")
    Rel(identity, queue, "AMQP / broker credentials, UserCreated")
    Rel(passenger, queue, "AMQP / broker credentials, consumer and publishing")
    Rel(passenger, pg, "PostgreSQL / service role")
    Rel(passenger, mongo, "MongoDB wire protocol / connection settings")
    Rel(passenger, otel, "OTLP / local collector")
```

## Non-functional requirements

| NFR | Target | How met |
| --- | --- | --- |
| Availability SLO | TBD — owner to confirm before ARB | HTTP readiness and liveness; gRPC service health checks |
| p95 latency | TBD — owner to confirm before ARB | Reuse the MongoDB projection for reads; measure with OpenTelemetry |
| RPO / RTO | TBD — owner to confirm before ARB | Coordinate database restore and RabbitMQ/outbox reconciliation |
| Peak load | TBD — owner to confirm before ARB | Measure endpoint throughput and queue backlog |
| Scaling model | One worker-enabled replica across both deployments | Explicit module switch gates the outbox worker and consumer |
| Retention | TBD — owner to confirm before ARB | Includes SQL/MongoDB passenger data and message payloads |

## Security & compliance

- **Data classification:** names, passport numbers and contact metadata are PII; restrict SQL, MongoDB, broker and operational access.
- **Encryption at rest:** production encryption and key ownership are TBD — owner to confirm before ARB.
- **Encryption in transit:** local Docker Compose uses development-only plaintext transports. Configure production database, broker and HTTP/TLS transport before cutover.
- **AuthN / AuthZ:** REST retains JWT issuer, audience and scope validation. gRPC intentionally remains unauthenticated and is not routed by the public gateway; network isolation and service-to-service authentication are ARB follow-ups.
- **Secrets:** local Compose uses development credentials. Production must inject a restricted PostgreSQL role, a MongoDB principal scoped to the Passenger read store, and RabbitMQ credentials.
- **Audit logging:** operational telemetry is not a PII access audit. Auditing, telemetry redaction and retention are TBD — owner to confirm before ARB.
- **Data residency / regions:** no region change is specified; production placement is TBD.
- **Policy sections satisfied:** no cloud resources or policy exemptions are added. Runtime isolation follows ADR 0003.
- **Threats considered:** public gRPC exposure, unintended cross-database access, PII exposure through persistence and message payloads, and overlapping queue consumers during cutover.

## Cost

| Item | Assumption | Monthly estimate |
| --- | --- | --- |
| Service compute | One worker-enabled replica; deployment platform and sizing TBD | TBD |
| SQL, MongoDB and broker | New logical databases on existing infrastructure locally; production storage, backup and broker capacity TBD | TBD |
| **Total** | Owner to confirm before ARB | **TBD** |

## Operations

- **On-call rotation:** Booking Platform Engineering; rotation details TBD.
- **Runbook:** prepare the local HTTPS certificate as described in the [README](../../README.md). From the repo root, run `docker compose -f deployments/docker-compose/docker-compose.yaml up -d --wait postgres mongo rabbitmq eventstore`, then `docker compose -f deployments/docker-compose/docker-compose.yaml up -d --build otel-collector booking_modular_monolith booking_gateway passenger-service`. The monolith provides Identity discovery and signing keys; the gateway exposes the issuer at `http://localhost:5100`. Passenger workers are off by default, including outside Compose. Passenger HTTP is at `http://localhost:5200`; gRPC uses h2c at `http://localhost:5201`.
  - For a broker/gRPC-only smoke test with no monolith Passenger consumer running, use `PASSENGER_SERVICE_BACKGROUND_PROCESSING_ENABLED=true docker compose -f deployments/docker-compose/docker-compose.yaml up -d --build passenger-service`; that command does not start the JWT issuer.
  - For existing Compose volumes, provision the new SQL role and database using the Passenger service statements in `deployments/configs/postgres/init-databases.sql`; Docker only runs initialization scripts on empty data directories.
- **Dashboards / alarms:** monitor `/health/ready`, `/alive`, `grpc.health.v1`, request latency/errors, queue age and error depth; dashboard and alert links TBD.
- **Migration / cut-over plan:** follow ADR 0003. Backfill and validate private stores, pause writes for the affected module, drain/account for pending messages, disable monolith Passenger workers (`MONOLITH_PASSENGER_BACKGROUND_PROCESSING_ENABLED=false` in Compose) and verify they stopped, then enable the new host's workers on one replica. Switch the gateway route and Booking gRPC destination explicitly; neither is changed here.
- **Rollback plan:** pause writes, stop the new workers, reconcile new writes and pending messages into the prior owner, then restore its worker switch and route destinations. Do not enable both worker sets.

## Policy exceptions requested

None.

## Consequences

- Positive: Passenger deploys without the monolith binaries or databases; consumers keep the same broker queue and contract.
- Negative: deployment adds a process, datastore provisioning and an ownership handover that must be coordinated.
- Follow-ups: implement production secrets/TLS and network policy, and validate the data migration before moving traffic.

## Open questions

- What are the production availability, latency, RPO/RTO, throughput and retention requirements?
- What production infrastructure, access audit controls and monthly budget should ARB approve?
- How will service-to-service gRPC authentication be introduced after the scaffolding phase?
