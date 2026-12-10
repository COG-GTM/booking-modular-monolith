# 0013. Per-service database, outbox/inbox, and MongoDB read-store isolation

- **Status:** Proposed
- **Date:** 2026-12-10
- **ARB ticket:** TO BE CREATED
- **Authors:** Devin (AB-492 implementation)
- **Owning team:** Booking Platform Engineering
- **Related ADRs:** [0001](0001-service-boundaries-and-strangler-migration.md), [0003](0003-data-ownership-and-cutover.md)

## Context

In the current modular monolith, three modules (`Flight`, `Identity`, `Passenger`) share a single PostgreSQL superuser (`postgres`) across separate databases, `Flight`/`Passenger`/`Booking` share a single MongoDB read database (`booking_modular_monolith_read`), and all four modules share a single `persist_message` PostgreSQL database (`PersistMessageDbContext`) and single background outbox processor. This shared outbox/inbox store and shared MongoDB read database create hard persistence coupling that blocks extracting individual modules into independent microservice hosts under the AB-488 strangler-fig migration.

ARB triggers: T2 (new/changed data stores — per-service Postgres databases/outbox tables and partitioned MongoDB read databases), T6 (authz boundary change — least-privilege per-service PostgreSQL roles with `REVOKE ALL ON DATABASE ... FROM PUBLIC`), T8 (shared `BuildingBlocks` platform abstractions across all four modules).

## Decision

We will isolate all persistence stores per module/service while preserving a working modular monolith for strangler-fig migration: each PostgreSQL-backed module (`Flight`, `Identity`, `Passenger`) owns its own database, least-privilege role, migrations, typed data seeders (`IDataSeeder<TContext>`), and co-located `persist_message` outbox/inbox table via `PersistMessageDbContext<TModule>`; `Booking` (EventStoreDB-backed) owns its own dedicated `booking_persist_message` PostgreSQL database and `booking_user` role for outbox/inbox persistence; MongoDB read models are partitioned into per-service databases (`flight_read`, `passenger_read`, `booking_read`) resolved via `MongoOptions:Services:<Module>`; and all module background processors (per-module outbox worker, Booking EventStoreDB `$all` subscription, and MassTransit module consumers) are gated by `Modules:<Module>:BackgroundProcessingEnabled` so only one host processes background work during side-by-side cutover.

## Alternatives considered

| Alternative | Pros | Cons | Why rejected |
| --- | --- | --- | --- |
| Do nothing (keep shared `persist_message` DB and shared `booking_modular_monolith_read`) | Zero code churn | Extracted services would compete on one shared outbox table without row locking and couple schemas across services | Directly violates AB-492 acceptance criteria and ADR 0003 |
| Separate outbox database per service (`flight_persist_message`, `identity_persist_message`, `passenger_persist_message`, `booking_persist_message`) | Outbox physically separate from domain DB | Doubles the number of Postgres databases/connections and forces distributed 2PC (`TransactionScope`) across two DBs even after extraction | Co-locating `persist_message` inside each Postgres-backed service's own DB eliminates cross-DB coupling while still giving Booking its own `booking_persist_message` DB |
| Row-level locking (`SELECT ... FOR UPDATE SKIP LOCKED`) on a shared outbox table | Allows concurrent monolith + host polling on one DB | Retains shared database coupling and does not isolate credentials or failure domains | Rejected per ADR 0003 and user design decision in favor of private stores + `Modules:<Module>:BackgroundProcessingEnabled` |

## Architecture

```mermaid
C4Container
    title Per-Service Database, Outbox/Inbox, and MongoDB Isolation (AB-492)
    Person(user, "Client / Gateway")
    System_Boundary(monolith, "Booking Modular Monolith / Extracted Hosts") {
        Container(flight, "Flight Module", ".NET 10", "Flight write/read API, EfTxFlightBehavior, PersistMessageBackgroundService<FlightRoot>")
        Container(identity, "Identity Module", ".NET 10", "Identity API & Duende IdP, EfTxIdentityBehavior, PersistMessageBackgroundService<IdentityRoot>")
        Container(passenger, "Passenger Module", ".NET 10", "Passenger API & consumers, EfTxPassengerBehavior, PersistMessageBackgroundService<PassengerRoot>")
        Container(booking, "Booking Module", ".NET 10", "Booking API & ESDB projections, PersistMessageBackgroundService<BookingRoot>")
        ContainerDb(flightPg, "flight_modular_monolith", "PostgreSQL 16", "Flight tables + Flight persist_message (flight_user)")
        ContainerDb(identityPg, "identity_modular_monolith", "PostgreSQL 16", "Identity tables + Identity persist_message (identity_user)")
        ContainerDb(passengerPg, "passenger_modular_monolith", "PostgreSQL 16", "Passenger tables + Passenger persist_message (passenger_user)")
        ContainerDb(bookingPg, "booking_persist_message", "PostgreSQL 16", "Booking persist_message outbox/inbox (booking_user)")
        ContainerDb(flightMongo, "flight_read", "MongoDB", "Flight read models")
        ContainerDb(passengerMongo, "passenger_read", "MongoDB", "Passenger read models")
        ContainerDb(bookingMongo, "booking_read", "MongoDB", "Booking read models")
        ContainerDb(esdb, "EventStoreDB", "EventStoreDB", "Booking event streams & $all checkpoint")
    }
    Rel(user, flight, "HTTPS / JWT")
    Rel(user, identity, "HTTPS / OIDC")
    Rel(user, passenger, "HTTPS / JWT")
    Rel(user, booking, "HTTPS / JWT")
    Rel(flight, flightPg, "TCP / Npgsql (flight_user)")
    Rel(flight, flightMongo, "TCP / Mongo wire")
    Rel(identity, identityPg, "TCP / Npgsql (identity_user)")
    Rel(passenger, passengerPg, "TCP / Npgsql (passenger_user)")
    Rel(passenger, passengerMongo, "TCP / Mongo wire")
    Rel(booking, esdb, "gRPC / ESDB")
    Rel(booking, bookingPg, "TCP / Npgsql (booking_user)")
    Rel(booking, bookingMongo, "TCP / Mongo wire")
```

## Non-functional requirements

| NFR | Target | How met |
| --- | --- | --- |
| Availability SLO | TBD — owner to confirm before ARB | Per-service stores isolate schema/connection-pool failures per module |
| p95 latency | TBD — owner to confirm before ARB | No extra network hops; outbox co-located in each Postgres-backed service's DB |
| RPO / RTO | TBD — owner to confirm before ARB | Independent per-service backups/restores enabled by separate databases |
| Peak load | TBD — owner to confirm before ARB | Independent connection pools per module DbContext |
| Scaling model | Single replica per module while `BackgroundProcessingEnabled=true` | Outbox pollers have no row locking and Booking ESDB `$all` subscription is single-consumer (ADR 0003) |
| Data retention | TBD — owner to confirm before ARB | Unchanged from monolith; `persist_message` rows retain existing lifecycle |

## Security & compliance

- **Data classification:** Identity and Passenger databases contain PII (names, emails, passport numbers); Flight and Booking contain operational/booking records.
- **Encryption at rest:** TBD — owner to confirm before ARB (cloud-managed KMS when deployed beyond local Compose/Aspire).
- **Encryption in transit:** Local Docker Compose/Aspire uses private bridge network; TLS to Postgres/Mongo/ESDB required in production deployments (TBD — owner to confirm before ARB).
- **AuthN / AuthZ:** PostgreSQL enforces database-level isolation via dedicated least-privilege roles (`flight_user`, `identity_user`, `passenger_user`, `booking_user`) with `REVOKE ALL ON DATABASE ... FROM PUBLIC`. Verified via integration tests and runtime `psql` checks that cross-database connections fail with SQLSTATE `42501` (`permission denied for database`).
- **Secrets:** Local dev credentials live in `appsettings.json` / `init-databases.sql` for local Docker only; production deployments must inject per-service connection strings via a secrets manager (Kubernetes Secrets / AWS Secrets Manager).
- **Audit logging:** Structured logs via OpenTelemetry/Serilog per module (`PersistMessageBackgroundService<TModule>`, `SeedManager`).
- **Data residency / regions:** TBD — owner to confirm before ARB.
- **Policy sections satisfied:** Least-privilege database access per service; no unapproved cloud infrastructure added.
- **Threats considered:** Cross-service lateral DB access (mitigated by per-service roles + `REVOKE FROM PUBLIC`); duplicate outbox/consumer execution during side-by-side cutover (mitigated by `Modules:<Module>:BackgroundProcessingEnabled`).

## Cost

| Item | Assumption | Monthly estimate |
| --- | --- | --- |
| Local dev / CI containers | Same single Postgres, Mongo, and EventStoreDB containers (logical DB/role split; removes separate `PostgresPersistTestContainer` in tests) | $0 (no new recurring cloud spend in AB-492) |
| Production dedicated DB instances (future extraction PRs) | TBD — owner to confirm before ARB | TBD — owner to confirm before ARB |
| **Total** | Logical isolation on existing local infra | **$0 incremental in AB-492** |

## Operations

- **On-call rotation:** TBD — owner to confirm before ARB.
- **Runbook:** TBD — owner to confirm before ARB.
- **Dashboards / alarms:** Existing OpenTelemetry + Prometheus + Grafana stack in `deployments/configs/`; `HealthCheck/Extensions.cs` now registers a Postgres health check per configured service connection string.
- **Rollback plan:** Legacy `PostgresOptions:ConnectionString:<Module>` and `PersistMessageOptions:ConnectionString` fallback keys remain supported in `BuildingBlocks.EFCore` and `BuildingBlocks.PersistMessageProcessor`, allowing config-only rollback if needed.
- **Migration / cut-over plan:** Each module runs its own `UseMigration<TDbContext>()` (with typed `IDataSeeder<TDbContext>`) and `UsePersistMessageMigration<TModule>()` independently. When extracting a service host, provision its new database per ADR 0003 and flip `Modules:<Module>:BackgroundProcessingEnabled=false` in the monolith while enabling it in the new host.

## Policy exceptions requested

| Rule | Resource | Justification | Compensating control | Expiry |
| --- | --- | --- | --- | --- |
| none | N/A | No policy exceptions required | N/A | N/A |

## Consequences

- Positive:
  - Eliminates the shared `persist_message` database across services.
  - Enforces credential-level database isolation in PostgreSQL (`42501` on cross-service access).
  - Partitions MongoDB read models into `flight_read`, `passenger_read`, and `booking_read`.
  - Scopes migrations and seeding independently per module (`IDataSeeder<TContext>`).
  - Implements the `Modules:<Module>:BackgroundProcessingEnabled` cutover gate across outbox workers, Booking ESDB `$all` subscription, and MassTransit consumers.
- Negative / risks:
  - Running multiple replicas with `BackgroundProcessingEnabled=true` can still cause duplicate outbox/ESDB processing until row-locking or leader election is introduced.
  - Existing local Docker volumes created prior to `init-databases.sql` must be recreated (or roles/DBs created manually) to pick up the new per-service roles.
- Follow-ups:
  - Provision separate physical DB instances and secrets-manager credentials when standalone service hosts are deployed to production.
  - Complete ARB sign-off on the final AB-488 epic PR before merging to `main`.

## Open questions

- Production NFR targets (availability SLO, p95 latency, RPO/RTO, retention, residency) and cloud DB sizing/cost estimates — owner to confirm before ARB.
- Whether MongoDB per-service authentication roles should also be provisioned in Docker Compose / production deployments.
