# 0025 — Strangler-fig cutover order, rollback, and monolith decommission

- **Status:** Proposed
- **Date:** 2026-12-10
- **ARB ticket:** TO BE CREATED
- **Authors:** Devin (AB-505, epic AB-488)
- **Owning team:** TBD — owner to confirm before ARB
- **Related ADRs:** [0001](0001-service-boundaries-and-strangler-migration.md), [0002](0002-inter-service-communication.md), [0003](0003-data-ownership-and-cutover.md), [0010](0010-yarp-api-gateway-single-ingress.md), [0013](0013-per-service-database-and-outbox-isolation.md), [0014](0014-standalone-identity-host.md), [0015](0015-shared-grpc-contracts-and-discovery.md), [0017](0017-standalone-booking-host.md), [0021](0021-rabbitmq-transport-for-integration-events.md), [0022](0022-standalone-flight-host.md)

## Context

All four standalone service hosts (Identity, Flight, Passenger, Booking), the YARP API Gateway (`src/Gateway`), isolated per-service databases, RabbitMQ messaging, and the cross-service E2E harness are now in place on the integration branch. To complete Phase 4 of epic AB-488, we need a reversible, wave-by-wave cutover procedure from the modular monolith (`src/Api`) to the standalone services, a data migration/backfill plan per bounded context, a Booking projection idempotency fix so EventStoreDB replay does not duplicate read models, and a clean mechanism to decommission the monolith host once all routes are served by standalone services.

ARB triggers: **T6** (network/auth ingress boundary change: `Gateway:MonolithDecommissioned=true` in `appsettings.microservices.json` removes the legacy `monolith` cluster and catch-all fallback routes so unknown paths return 404, and moves Gateway's `Jwt:MetadataAddress` OIDC discovery/JWKS fetch to the standalone `identity` host) and **T8** (cross-domain cutover, rollback, and monolith decommission affecting all four bounded contexts and the shared Gateway ingress).

## Decision

We will execute the strangler-fig cutover in five sequential, reversible waves — **Passenger → Flight → Booking → Identity → Monolith Decommission** — governed by the [Cutover, Rollback & Monolith Decommission Runbook](../runbooks/microservices-cutover-and-rollback.md). Each wave starts the standalone host dark (`Modules:<Module>:BackgroundProcessingEnabled=false`), backfills its private stores, optionally validates read paths via a header-gated YARP canary route (`X-Canary-Route`), drains and disables the monolith's background workers, flips the Gateway route cluster and any dependent gRPC/`Jwt:MetadataAddress` targets, and preserves an explicit reverse rollback path. To support safe EventStoreDB replay during Wave 3, `BookingProjection.Apply` now matches existing read models on the stable `BookId` rather than the generated MongoDB row `Id`. For Wave 5, `src/Api` gains per-module composition switches (`Modules:<Module>:Enabled`, defaulting to `true` for strangler-fig coexistence), `src/Gateway` gains `Gateway:MonolithDecommissioned` (`appsettings.microservices.json`) to drop legacy `monolith` routes/clusters, and `deployments/docker-compose/docker-compose.microservices.yaml` provides the post-cutover deployment without the monolith host.

## Alternatives considered

| Alternative | Pros | Cons | Why rejected |
| --- | --- | --- | --- |
| Do nothing (keep monolith running indefinitely behind Gateway) | Zero cutover effort | Maintains duplicate runtime, shared blast radius, and ongoing monolith database/hosting cost | Fails to realize the microservices migration and leaves `src/Api` permanently coupled |
| Big-bang cutover of all four modules at once | Shorter calendar timeline; no coexistence key/gRPC coordination | Combines four database backfills, OIDC issuer migration, and all route flips into one high-risk blast radius | Violates ADR 0001 strangler-fig incremental risk reduction |
| Percentage-based split traffic for write endpoints during canary | Gradual traffic ramp | Monolith and standalone hosts own separate databases; concurrent writes to both stores cause split-brain divergence and complex reconciliation | Violates ADR 0003 single-owner invariant; canary routing is restricted to read-only header-gated verification |

## Architecture

```mermaid
C4Container
    title Post-cutover microservices topology (Wave 5 — monolith decommissioned)
    Person(client, "API / OIDC client")
    System_Boundary(b, "booking-microservices") {
        Container(gw, "YARP Gateway", "ASP.NET Core 10", "Single ingress (:5100), MonolithDecommissioned=true, JWT/CORS/RateLimit")
        Container(id, "Identity Host", "ASP.NET Core 10", "OIDC / Duende IdentityServer (:8080)")
        Container(fl, "Flight Host", "ASP.NET Core 10", "Flight API (:5202) + gRPC (:5203)")
        Container(pa, "Passenger Host", "ASP.NET Core 10", "Passenger API (:5200) + gRPC (:5201)")
        Container(bk, "Booking Host", "ASP.NET Core 10", "Booking API (:8080) + ESDB $all projection")
        Container(rmq, "RabbitMQ", "AMQP", "MassTransit integration events")
        ContainerDb(id_db, "identity_service", "PostgreSQL", "Users, roles, grants")
        ContainerDb(fl_db, "flight_service + flight_service_read", "PostgreSQL + MongoDB", "Flights, seats, read models")
        ContainerDb(pa_db, "passenger_service + passenger_service_read", "PostgreSQL + MongoDB", "Passengers, read models")
        ContainerDb(bk_db, "EventStoreDB + booking_host_outbox + booking_host_read", "ESDB + PostgreSQL + MongoDB", "Booking streams, outbox, projections")
    }
    Rel(client, gw, "HTTP(S), Bearer JWT / OIDC")
    Rel(gw, id, "HTTP, OIDC + Bearer JWT + JWKS MetadataAddress")
    Rel(gw, fl, "HTTP, Bearer JWT")
    Rel(gw, pa, "HTTP, Bearer JWT")
    Rel(gw, bk, "HTTP, Bearer JWT")
    Rel(bk, fl, "Private gRPC :5203 (no service auth; ARB follow-up)")
    Rel(bk, pa, "Private gRPC :5201 (no service auth; ARB follow-up)")
    Rel(id, rmq, "AMQP, broker credentials")
    Rel(fl, rmq, "AMQP, broker credentials")
    Rel(pa, rmq, "AMQP, broker credentials")
    Rel(bk, rmq, "AMQP, broker credentials")
    Rel(id, id_db, "SQL, identity_service_user")
    Rel(fl, fl_db, "SQL + Mongo, flight_service_user")
    Rel(pa, pa_db, "SQL + Mongo, passenger_service_user")
    Rel(bk, bk_db, "ESDB + SQL + Mongo, booking_host_user")
```

## Non-functional requirements

| NFR | Target | How met |
| --- | --- | --- |
| Availability SLO | TBD — owner to confirm before ARB | Wave-by-wave cutover with config-only YARP flips; Gateway runs stateless replicas |
| p95 latency | Within `<= 1.5x` monolith baseline per wave | Measured via Gateway request logs and Prometheus `/metrics` before/after each wave |
| RPO / RTO | TBD — owner to confirm before ARB | Brief write pause + outbox drain during handover; route-flip rollback in `< 1 min` (reconciliation duration depends on cutover window writes) |
| Peak load | TBD — owner to confirm before ARB | Unchanged per-service capacity; Gateway enforces per-client rate limiting |
| Scaling model | Horizontal for stateless HTTP; **1 replica** per worker-enabled host | Enforced by `Modules:<Module>:BackgroundProcessingEnabled` single-owner invariant ([ADR 0003](0003-data-ownership-and-cutover.md)) |
| Data retention | TBD — owner to confirm before ARB | Legacy monolith databases are backed up and retained read-only for the retention window before retirement |

## Security & compliance

- **Data classification:** Identity credentials and signing keys (`tempkey.jwk`, `DataProtection-Keys`) are sensitive; passenger passport numbers and account identifiers are PII.
- **Encryption at rest / in transit:** Production TLS termination at Gateway/load balancer and encrypted backing stores are TBD before ARB (unchanged from ADR 0010). Local Compose uses HTTP on loopback.
- **AuthN / AuthZ:** Gateway validates Bearer JWTs at the edge (`ApiScope`) and downstream hosts re-validate them. During Wave 4, shared operator-provisioned `tempkey.jwk` and `DataProtection-Keys` preserve token continuity across monolith and `identity-service` without exposing key material to Gateway or unrelated hosts. Removing `monolith-fallback` in Wave 5 shrinks the attack surface by returning `404` for unmapped paths.
- **Secrets management:** Each service connects only to its own database role (`*_service_user` / `booking_host_user`). Legacy monolith DB credentials are revoked after Wave 5.
- **Audit logging:** Gateway logs every request with `route`, `cluster`, `destination`, `correlationId`, and `traceId`, providing an auditable trail of cutover and rollback flips.
- **Data residency / regions:** Unchanged.
- **Policy sections satisfied:** No cloud infrastructure added (no `policy/approved-infra.yaml` in repo); no new external vendor.

## Cost

| Item | Assumption | Monthly estimate |
| --- | --- | --- |
| Coexistence overlap (Waves 1–4) | Temporary parallel running of monolith + extracted hosts | TBD — owner to confirm before ARB |
| Post-cutover savings (Wave 5) | Removal of monolith compute + eventual retirement of legacy monolith DBs | TBD — net reduction once monolith is removed |
| **Total** | | TBD — owner to confirm before ARB |

## Operations

- **Owning team / on-call rotation:** TBD — owner to confirm before ARB.
- **Runbook:** [docs/runbooks/microservices-cutover-and-rollback.md](../runbooks/microservices-cutover-and-rollback.md).
- **Dashboards / alarms:** Gateway Prometheus `/metrics`, OTel Collector/Tempo traces, structured Gateway logs (`cluster`, `route`, `correlationId`), RabbitMQ `_error` queue depth, Postgres `persist_messages` pending count, and Booking ESDB projection lag.
- **Rollback plan:** Documented per wave in Section 6 of the runbook and verified live via `scripts/validate-cutover-rollback.sh` and `GatewayCutoverDecommissionTests`.

## Policy exceptions requested

| Rule | Resource | Justification | Compensating control | Expiry |
| --- | --- | --- | --- | --- |
| none | | | | |

## Consequences

- Positive: deterministic, reversible wave-by-wave migration path; idempotent Booking ESDB replay; clean post-cutover Gateway behavior (404 for unknown routes instead of 502 against a dead monolith); runnable monolith-free Compose deployment (`docker-compose.microservices.yaml`).
- Negative / risks: `src/Api` remains in the repository until existing module `Integration.Test` fixtures and Aspire `AppHost` migrate to standalone hosts; rollback after writes requires delta reconciliation because databases are isolated per service.
- Follow-ups: migrate module integration tests off `Api.csproj` so `src/Api` can be deleted from source; complete ARB review for service-to-service gRPC authentication ([ADR 0002](0002-inter-service-communication.md)).

## Open questions

- Confirm production owning teams, on-call rotation, quantitative SLO/RPO/RTO targets, database retention period, and production TLS/secret-delivery mechanism before ARB sign-off.
