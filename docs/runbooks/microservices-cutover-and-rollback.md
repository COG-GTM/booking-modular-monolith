# Microservices Cutover, Rollback & Monolith Decommission Runbook

**Ticket:** AB-505 (Epic AB-488) · **Related ADRs:** [0001](../adr/0001-service-boundaries-and-strangler-migration.md), [0003](../adr/0003-data-ownership-and-cutover.md), [0010](../adr/0010-yarp-api-gateway-single-ingress.md), [0013](../adr/0013-per-service-database-and-outbox-isolation.md), [0014](../adr/0014-standalone-identity-host.md), [0015](../adr/0015-shared-grpc-contracts-and-discovery.md), [0017](../adr/0017-standalone-booking-host.md), [0021](../adr/0021-rabbitmq-transport-for-integration-events.md), [0022](../adr/0022-standalone-flight-host.md), [0025](../adr/0025-cutover-rollback-and-monolith-decommission.md)

This runbook governs the strangler-fig cutover from the shared modular monolith (`src/Api`) to the four standalone service hosts behind the YARP API Gateway (`src/Gateway`), the reversible rollback procedure for every wave, and the final decommission of the monolith host.

---

## 1. Non-Negotiable Operational Invariants

1. **Single active writer & worker per bounded context.** Never run `Modules:<Module>:BackgroundProcessingEnabled=true` on both the monolith and the extracted service host at the same time. Outbox pollers have no row locking and Booking's EventStoreDB `$all` subscription is single-consumer; run **at most one worker-enabled replica** per module while background processing is enabled ([ADR 0003](../adr/0003-data-ownership-and-cutover.md)).
2. **Private databases per service.** Extracted hosts always use their own new databases and roles (`*_service` / `booking_host_outbox` / `*_service_read` / `booking_host_read`), never the monolith's `*_modular_monolith` databases.
3. **Stable public ingress and OIDC issuer.** All clients call the YARP Gateway (`http://localhost:5100` in Compose; public HTTPS origin in production). `AuthOptions:IssuerUri` and `Jwt:Authority` remain pinned to the gateway's public URL across every wave.
4. **Identity key continuity during coexistence.** Before cutting Identity over, both the monolith and `identity-service` must share the same operator-provisioned `tempkey.jwk` (`AuthOptions:SigningKeyPath`) and durable `DataProtection-Keys` volume (`AuthOptions:DataProtectionKeysPath` + matching `AuthOptions:DataProtectionApplicationName`). Never commit or reuse the repository's dev `src/Api/src/tempkey.jwk` in production.
5. **Kubernetes pod hygiene.** Set `enableServiceLinks: false` on all pods so Kubernetes does not inject `EVENTSTORE_*` service-link environment variables that collide with EventStoreDB client configuration.
6. **Internal gRPC stays private.** Never expose `passenger:5201` or `flight:5203` through the gateway. Service-to-service gRPC authentication is tracked as an ARB follow-up ([ADR 0002](../adr/0002-inter-service-communication.md)).

---

## 2. Service & Store Inventory

| Bounded Context | Standalone Host | Ports (HTTP / gRPC) | Readiness Probe | Monolith Store(s) | Standalone Store(s) | Gateway Route ID(s) |
| --- | --- | --- | --- | --- | --- | --- |
| **Passenger** | `src/Modules/Passenger/Host` | `5200` / `5201` | `GET /health/ready` | PG `passenger_modular_monolith` (`passenger_user`), Mongo `passenger_read` | PG `passenger_service` (`passenger_service_user`), Mongo `passenger_service_read` | `passenger-api` (`/api/{version}/passenger/{**catch-all}`) |
| **Flight** | `src/Modules/Flight/Host` | `5202` / `5203` | `GET /health/ready` | PG `flight_modular_monolith` (`flight_user`), Mongo `flight_read` | PG `flight_service` (`flight_service_user`), Mongo `flight_service_read` | `flight-api` (`/api/{version}/flight/{**catch-all}`) |
| **Booking** | `src/Modules/Booking/Host` | `8080` / — | `GET /health/ready` | ESDB `eventstore`, PG `booking_persist_message` (`booking_user`), Mongo `booking_read` | ESDB `booking-eventstore` (or dedicated `eventstore`), PG `booking_host_outbox` (`booking_host_user`), Mongo `booking_host_read` | `booking-api` (`/api/{version}/booking/{**catch-all}`) |
| **Identity** | `src/Modules/Identity/Host` | `8080` (`5204` host) / — | `GET /health` | PG `identity_modular_monolith` (`identity_user`) | PG `identity_service` (`identity_service_user`) | `identity-oidc` (`/connect/{**catch-all}`), `identity-discovery` (`/.well-known/{**catch-all}`), `identity-api` (`/api/{version}/identity/{**catch-all}`) |

---

## 3. Cutover Order & Rationale

Execute the migration in **five sequential waves**. Do not start the next wave until the current wave has passed its bake window with zero elevated error rate, zero dead-letter growth, and normal latency.

1. **Wave 1 — Passenger:** Leaf consumer of `UserCreated` from RabbitMQ and gRPC server for Booking. Lowest blast radius; validates RabbitMQ consumer handover, Postgres+Mongo backfill, and Booking's `Grpc:PassengerAddress` repointing.
2. **Wave 2 — Flight:** Independent catalog and seat-inventory domain plus gRPC server for Booking. Validates Postgres+Mongo backfill, high-read catalog routes, and Booking's `Grpc:FlightAddress` repointing.
3. **Wave 3 — Booking:** Orchestrates `Flight` and `Passenger` over gRPC, writes to EventStoreDB, publishes `BookingCreated` via its own Postgres outbox, and projects to MongoDB. Cuts over after both gRPC dependencies are already standalone so Booking never points back at the monolith for gRPC.
4. **Wave 4 — Identity:** Highest blast radius — issues and signs bearer tokens for every service. Cuts over last once all downstream services are stable, using shared `tempkey.jwk` and `DataProtection-Keys` so in-flight tokens remain valid across the switch.
5. **Wave 5 — Monolith Decommission:** Confirm zero traffic on the `monolith` cluster. On existing deployments, keep the explicit Gateway route-to-cluster and cluster destination overrides for the standalone services, retain the deployment's Identity discovery settings, and set `Gateway__MonolithDecommissioned=true`. Use `ASPNETCORE_ENVIRONMENT=microservices` only for the local post-cutover Compose stack; the profile uses local Compose service addresses. Then disable module composition in `src/Api` (`Modules:<Module>:Enabled=false`), stop and remove the monolith host, and archive legacy databases after the retention window.

---

## 4. Canary & Dark-Launch Guidance

### Dark Launch (Every Wave — Mandatory Before Traffic Flip)

1. Deploy the standalone host with `Modules__<Module>__BackgroundProcessingEnabled=false`.
2. Confirm `/health/ready` (or `/health` for Identity) returns HTTP 200 and the host can reach its private PostgreSQL, MongoDB, RabbitMQ, and (for Booking) EventStoreDB + gRPC dependencies.
3. Confirm JWT validation against the current `Jwt:MetadataAddress` (monolith during Waves 1–3; `identity` during Wave 4).
4. Run read-only smoke queries directly against the host's private network address or via a header-gated canary route before moving general traffic.

### Header-Based Canary Routing (Read-Only / Verification Traffic)

YARP supports higher-priority header-matched routes alongside the default route. To send opted-in QA/canary requests to a standalone service while general traffic stays on the monolith, add a temporary route with a lower `Order` (e.g., `-10`) and an exact header match:

```json
"ReverseProxy": {
  "Routes": {
    "flight-api-canary": {
      "ClusterId": "flight",
      "AuthorizationPolicy": "ApiScope",
      "CorsPolicy": "gateway-cors",
      "RateLimiterPolicy": "per-client",
      "Order": -10,
      "Match": {
        "Path": "/api/{version}/flight/{**catch-all}",
        "Methods": ["GET", "HEAD", "OPTIONS"],
        "Headers": [
          { "Name": "X-Canary-Route", "Values": ["flight-service"], "Mode": "ExactHeader" }
        ]
      },
      "Transforms": [{ "RequestHeaderOriginalHost": "true" }]
    }
  }
}
```

**Stateful write warning:** Because monolith and standalone hosts write to **separate databases**, do **not** run percentage-based split traffic for write endpoints (`POST`/`PUT`/`DELETE`). Use header-gated canary routing strictly for read verification against backfilled data, and execute write cutover atomically per wave using the drain-and-flip procedure below.

### Golden Signals & Abort Criteria

Monitor these signals via Prometheus (`/metrics`), OTel Collector/Tempo, and Gateway structured logs (`route`, `cluster`, `destination`, `correlationId`, `traceId`) during every wave:

| Signal | Healthy Baseline | Rollback Trigger |
| --- | --- | --- |
| Gateway 5xx rate on flipped route | `< 0.1%` | `>= 1%` for 2 consecutive minutes or any sustained 502/503 |
| Gateway p95 latency on flipped route | Within `<= 1.5x` monolith baseline | `> 2x` baseline for 5 minutes |
| RabbitMQ `_error` / `_skipped` queues | `0` new messages | Any unhandled consumer fault spike |
| Outbox pending rows (`persist_message` where `message_status = 1 AND delivery_type <> 2`, excluding inbox rows) | Drains within `2x` `PersistMessageOptions:Interval` | Monotonically growing backlog for 3 minutes |
| Booking ESDB projection lag | `< 5s` behind `$all` head | Lag growing continuously or duplicate read-model rows |
| Auth 401 rate after Wave 4 | Equal to pre-cutover baseline | Any jump in signature/issuer validation failures |

---

## 5. Per-Service Data Migration & Backfill Plan

Perform initial backfill **before** the maintenance/handover window, then reconcile the final delta during the brief write-pause window. PostgreSQL in Compose already runs with `wal_level=logical` to support logical replication where near-zero-downtime sync is required.

### Wave 1 — Passenger (`passenger_modular_monolith` -> `passenger_service`)

1. **Schema bootstrap:** Apply EF Core migrations to `passenger_service` before starting the host (`dotnet ef database update` or a pre-generated SQL migration script).
2. **PostgreSQL backfill:** Copy domain tables (excluding `persist_message` processed history) from `passenger_modular_monolith` into `passenger_service` via `pg_dump -Fc --data-only --table=passenger` + `pg_restore`, or PostgreSQL logical replication (`CREATE PUBLICATION` / `CREATE SUBSCRIPTION`) until lag is `0`.
3. **MongoDB read-model backfill:** Copy the `passenger` collection from `passenger_read` (or legacy `booking_modular_monolith_read` if not yet split) into `passenger_service_read` using `mongodump` / `mongorestore`.
4. **Parity check:** Compare row counts and latest timestamps between `passenger_modular_monolith` and `passenger_service`, and document counts between `passenger_read.passenger` and `passenger_service_read.passenger`.

### Wave 2 — Flight (`flight_modular_monolith` -> `flight_service`)

1. **Schema bootstrap:** Apply EF Core migrations to `flight_service` **before** starting `flight-service` (`dotnet ef database update` or a SQL migration bundle). Do not start `flight-service` against an empty database prior to backfill, because `FlightDataSeeder` inserts default catalog rows on startup that will conflict with primary keys from `flight_modular_monolith`.
2. **PostgreSQL backfill:** Replicate `airport`, `aircraft`, `flight`, and `seat` (including current `is_deleted` / seat reservation state) from `flight_modular_monolith` to `flight_service` before first host boot. Do not copy already-processed rows from `persist_message`.
3. **MongoDB read-model backfill:** Copy `flight`, `airport`, `aircraft`, and `seat` collections from `flight_read` to `flight_service_read`.
4. **Parity check:** Verify flight counts, seat availability counts per flight, and latest reservation timestamps match before flipping writes.

### Wave 3 — Booking (EventStoreDB + `booking_persist_message` -> `booking_host_outbox` + `booking_host_read`)

1. **Drain outbox before handover:** Pause booking writes, wait for `booking_persist_message` pending rows to reach `0`, and disable `Modules__Booking__BackgroundProcessingEnabled=false` on the monolith. Do **not** copy processed rows from `booking_persist_message` to `booking_host_outbox`.
2. **EventStoreDB stream migration:** Replicate `Booking-*` domain event streams from the monolith's EventStoreDB to the dedicated Booking EventStoreDB using EventStoreDB catch-up export/import or Replicator.
3. **Do NOT copy `CheckpointStored`:** As documented in [ADR 0003](../adr/0003-data-ownership-and-cutover.md), `$all` commit positions are local to each EventStoreDB instance. Leave the destination `checkpoint` collection empty so Booking's `$all` subscription replays from the beginning of the destination EventStoreDB.
4. **Idempotent read-model rebuild:** `BookingProjection.Apply` matches on the stable `BookId` (fixed in AB-505), so replaying `BookingCreatedDomainEvent` from the beginning of the destination EventStoreDB into `booking_host_read` is idempotent and produces zero duplicate rows.
5. **Parity check:** Compare **distinct `bookId` counts** (`db.booking.distinct("bookId").length`) in `booking_read.booking` vs `booking_host_read.booking` (so any pre-fix replay duplicates in `booking_read` do not cause a false mismatch) and spot-check `bookId`, `trip.flightNumber`, and `trip.seatNumber`.

### Wave 4 — Identity (`identity_modular_monolith` -> `identity_service`)

1. **Provision shared key material first:** Mount the same operator-provisioned `tempkey.jwk` and durable `DataProtection-Keys` volume into both the monolith and `identity-service` with identical `AuthOptions__DataProtectionApplicationName`. Verify both hosts publish the shared `kid` in `/.well-known/openid-configuration/jwks`.
2. **Schema & user backfill:** Apply EF Core migrations to `identity_service` **before** first host boot (so `IdentityDataSeeder` does not pre-insert roles before backfill) and disable demo seeding (`IDENTITY_SERVICE_SEED_DEMO_USERS=false` / `AuthOptions__SeedDemoUsers=false` in production). Replicate ASP.NET Core Identity snake_case tables (`asp_net_users`, `asp_net_roles`, `asp_net_user_roles`, `asp_net_user_claims`, `asp_net_user_logins`, `asp_net_user_tokens`, `asp_net_role_claims`) and any Duende persisted grants from `identity_modular_monolith` to `identity_service`. Password hashes (`password_hash`, `security_stamp`) transfer verbatim.
3. **Parity check:** Confirm user counts and role assignments match, and test `/connect/token` directly against `identity-service` with a test account before flipping gateway routes.

---

## 6. Wave-by-Wave Cutover & Rollback Procedures

> **Compose hostname note:** In the coexistence Compose stack (`deployments/docker-compose/docker-compose.yaml`), standalone service hostnames are `passenger-service`, `flight-service`, and `identity-service`. For **Wave 3**, drain the monolith's Booking outbox **before** applying `docker-compose.booking.yaml` (hostname `booking-host`), because that overlay switches `booking-api` to `booking-host` and disables the monolith Booking worker. In the fresh local-dev post-cutover stack (`docker-compose.microservices.yaml`), hostnames are `passenger`, `flight`, `booking`, and `identity`. The commands below use the **coexistence** hostnames during Waves 1–4.

### Wave 1: Passenger

**Cutover:**
1. Complete Postgres schema migration & backfill + Mongo backfill + parity check (Section 5).
2. Deploy `passenger-service` (1 replica) with `Modules__Passenger__BackgroundProcessingEnabled=false`; verify `GET /health/ready` returns `200`.
3. Drain monolith Passenger outbox (`persist_message` where `message_status = 1 AND delivery_type <> 2`) and consumers, then set `MONOLITH_PASSENGER_BACKGROUND_PROCESSING_ENABLED=false` on the monolith; confirm monolith stopped consuming Passenger queues.
4. Reconcile final Passenger data delta.
5. Enable `PASSENGER_SERVICE_BACKGROUND_PROCESSING_ENABLED=true` on `passenger-service` (1 replica).
6. Repoint Booking's gRPC client to `Grpc__PassengerAddress=http://passenger-service:5201`.
7. Flip Gateway route:
   ```text
   ReverseProxy__Routes__passenger-api__ClusterId=passenger
   ReverseProxy__Clusters__passenger__Destinations__primary__Address=http://passenger-service:5200
   ```
8. Verify `GET /api/v1/passenger/{id}` via Gateway returns `200` and logs show `cluster passenger`.

**Rollback:**
1. Enter a brief write-pause window for Passenger mutations (including pausing Identity `UserCreated` publishing/consumption) so `RegisterNewUserHandler` cannot queue new projections mid-rollback.
2. Wait for `passenger_service` outbox (`persist_message` where `message_status = 1 AND delivery_type <> 2`) to drain to `0`, then set `PASSENGER_SERVICE_BACKGROUND_PROCESSING_ENABLED=false` on `passenger-service` and wait for in-flight consumers to exit.
3. Reconcile **both newly created Passenger rows and updates to existing rows** (e.g., `CompleteRegisterPassenger` updates) from `passenger_service` and `passenger_service_read` back into `passenger_modular_monolith` and `passenger_read` (upsert by primary key).
4. Repoint Booking's `Grpc__PassengerAddress` back to the monolith gRPC endpoint and flip Gateway `ReverseProxy__Routes__passenger-api__ClusterId=monolith`.
5. Set `MONOLITH_PASSENGER_BACKGROUND_PROCESSING_ENABLED=true` on the monolith, end the write pause, and verify `GET /api/v1/passenger/{id}` logs `cluster monolith`.

### Wave 2: Flight

**Cutover:**
1. Complete Postgres schema migration & backfill + Mongo backfill + parity check (Section 5).
2. Deploy `flight-service` (1 replica) with `Modules__Flight__BackgroundProcessingEnabled=false`; verify `GET /health/ready` returns `200`.
3. Enter a brief write-pause window for Flight and Booking mutations (holding `ReserveSeatAsync` calls), drain monolith Flight outbox (`persist_message` where `message_status = 1 AND delivery_type <> 2`) and consumers, then set `MONOLITH_FLIGHT_BACKGROUND_PROCESSING_ENABLED=false` on the monolith.
4. Reconcile final Flight/Seat delta.
5. Enable `FLIGHT_HOST_BACKGROUND_PROCESSING_ENABLED=true` on `flight-service` (1 replica).
6. Repoint Booking's gRPC client to `Grpc__FlightAddress=http://flight-service:5203`.
7. Flip Gateway route and end the write-pause window:
   ```text
   ReverseProxy__Routes__flight-api__ClusterId=flight
   ReverseProxy__Clusters__flight__Destinations__primary__Address=http://flight-service:5202
   ```
8. Verify `GET /api/v1/flight/get-available-flights` and `GET /api/v1/flight/get-available-seats/{id}` via Gateway log `cluster flight`.

**Rollback:**
1. Enter a brief write-pause window for Flight and Booking mutations (including `POST /api/v1/flight/reserve-seat` and Booking gRPC calls) so no writes hit stale monolith seat data.
2. Wait for `flight_service` outbox (`persist_message` where `message_status = 1 AND delivery_type <> 2`) to drain to `0`, then set `FLIGHT_HOST_BACKGROUND_PROCESSING_ENABLED=false` on `flight-service`.
3. Reconcile all seat reservations and flight mutations (inserts and updates) accepted during the cutover window back to `flight_modular_monolith` / `flight_read` **before** restoring monolith Flight routing.
4. Repoint Booking's `Grpc__FlightAddress` back to the monolith gRPC endpoint and flip Gateway `ReverseProxy__Routes__flight-api__ClusterId=monolith`.
5. Set `MONOLITH_FLIGHT_BACKGROUND_PROCESSING_ENABLED=true` on the monolith, end the write pause, and verify `GET /api/v1/flight/get-available-flights` logs `cluster monolith`.

### Wave 3: Booking

**Cutover:**
1. Pause Booking writes briefly; wait for monolith `booking_persist_message` outbox (`persist_message` where `message_status = 1 AND delivery_type <> 2`) to drain to `0` **before** applying `docker-compose.booking.yaml` or disabling monolith Booking workers.
2. Set `Modules__Booking__BackgroundProcessingEnabled=false` on the monolith and confirm its `$all` subscription stopped.
3. Replicate EventStoreDB streams (without `CheckpointStored`) to Booking's EventStoreDB (Section 5).
4. Deploy `booking-host` (1 replica) with `Modules__Booking__BackgroundProcessingEnabled=true`, `Grpc__FlightAddress=http://flight-service:5203`, and `Grpc__PassengerAddress=http://passenger-service:5201`; verify `GET /health/ready` returns `200` and wait for distinct `bookId` count in `booking_host_read` to match `booking_read`.
5. Flip Gateway route and end the Booking write pause:
   ```text
   ReverseProxy__Routes__booking-api__ClusterId=booking
   ReverseProxy__Clusters__booking__Destinations__primary__Address=http://booking-host:8080
   ```
7. Verify `POST /api/v1/booking` via Gateway logs `cluster booking`, writes to Booking's EventStoreDB, projects to `booking_host_read`, and reserves the seat in `flight-service`.

**Rollback:**
1. Enter a brief write-pause window for Booking mutations so no new bookings land on either store during handover.
2. Wait for `booking_host_outbox` (`persist_message` where `message_status = 1 AND delivery_type <> 2`) to drain to `0` while `booking-host`'s worker is still running, **then** set `Modules__Booking__BackgroundProcessingEnabled=false` on `booking-host`.
3. Reconcile any new `Booking-*` events appended during the cutover window back into the monolith EventStoreDB **before** restoring monolith Booking routing.
4. Flip Gateway `ReverseProxy__Routes__booking-api__ClusterId=monolith` and set `Modules__Booking__BackgroundProcessingEnabled=true` on the monolith.
5. End the write pause and verify `POST /api/v1/booking` logs `cluster monolith`.

### Wave 4: Identity

**Cutover:**
1. Confirm shared `tempkey.jwk` + `DataProtection-Keys` volume + `AuthOptions__DataProtectionApplicationName` are mounted on both monolith and `identity-service`, and `AuthOptions__IssuerUri` equals the public Gateway URL.
2. Complete PostgreSQL schema migration & user/role/grant backfill + parity check (Section 5).
3. Deploy `identity-service` (1 replica) with `Modules__Identity__BackgroundProcessingEnabled=false` and `IDENTITY_SERVICE_SEED_DEMO_USERS=false`; verify `GET /health` returns `200`.
4. Enter a brief Identity write/login pause, drain monolith Identity outbox (`persist_message` where `message_status = 1 AND delivery_type <> 2`), and set `MONOLITH_IDENTITY_BACKGROUND_PROCESSING_ENABLED=false` on the monolith.
5. Reconcile **all** final Identity deltas (newly registered users, role/claim updates, password hashes, security stamps, and lockout state `lockout_end` / `access_failed_count`).
6. Set `IDENTITY_SERVICE_BACKGROUND_PROCESSING_ENABLED=true` on `identity-service` (1 replica).
7. Update `Jwt__MetadataAddress=http://identity-service:8080/.well-known/openid-configuration` on Gateway, `flight-service`, `passenger-service`, and `booking-host`.
8. Flip all three Identity Gateway routes together:
   ```text
   ReverseProxy__Routes__identity-oidc__ClusterId=identity
   ReverseProxy__Routes__identity-discovery__ClusterId=identity
   ReverseProxy__Routes__identity-api__ClusterId=identity
   ReverseProxy__Clusters__identity__Destinations__primary__Address=http://identity-service:8080
   ```
9. Verify:
   - Existing tokens issued before Wave 4 still validate on Flight, Passenger, and Booking.
   - `POST /connect/token` returns a valid JWT with `iss` equal to the Gateway URL.
   - `POST /api/v1/identity/register-user` publishes `UserCreated` over RabbitMQ and creates a Passenger projection in `passenger_service_read`.

**Rollback:**
1. Enter a brief maintenance/write-pause window for Identity mutations (registrations, password/lockout changes, and token issuance) so locked-out accounts cannot authenticate against stale monolith records.
2. Wait for `identity_service` outbox (`persist_message` where `message_status = 1 AND delivery_type <> 2`) to drain to `0`, then set `IDENTITY_SERVICE_BACKGROUND_PROCESSING_ENABLED=false` on `identity-service`.
3. Reconcile **all** Identity changes from the cutover window — newly registered users, role/claim changes, password hashes, security stamps, and lockout state (`lockout_end`, `access_failed_count`) — from `identity_service` back to `identity_modular_monolith` **before** restoring monolith Identity routing.
4. Restore `Jwt__MetadataAddress` on Gateway and services to the monolith discovery URL and flip `identity-oidc`, `identity-discovery`, and `identity-api` `ClusterId` back to `monolith`.
5. Set `MONOLITH_IDENTITY_BACKGROUND_PROCESSING_ENABLED=true` on the monolith, end the maintenance pause, and verify `/connect/token` and `/api/v1/identity/register-user` log `cluster monolith`.

---

## 7. Wave 5 — Monolith Decommission Procedure

Execute Wave 5 only after Waves 1–4 have completed their bake period and Gateway logs/metrics confirm **zero requests** routed to `cluster monolith`.

1. **Disable monolith fallback routes on Gateway:**
   On the local post-cutover stack, set `ASPNETCORE_ENVIRONMENT=microservices` to load `src/Gateway/src/appsettings.microservices.json`, which supplies standalone routes, destinations, Identity discovery and the decommission flag. On an already-repointed deployment, keep its service addresses and Identity discovery settings and set `Gateway__MonolithDecommissioned=true`. Confirm all module routes target their standalone clusters before enabling it; the flag removes the `monolith` cluster and routes that still target it, but does not repoint them.

   In `docker-compose.microservices.yaml`, both catch-all routes still target `monolith` before filtering, so the gateway removes them and returns `404` for unmatched paths. The Helm chart and `docker-compose.services.yaml` instead route `api-fallback` and `monolith-fallback` to `identity-service`. The flag leaves those routes active: requests that match a catch-all are subject to that route's policy and are forwarded to Identity if permitted, rather than receiving a gateway-generated no-route `404`.
2. **Disable module composition in `src/Api` (staged drain):**
   `src/Api/src/Program.cs` supports per-module composition switches (`Modules:<Module>:Enabled`, default `true`). As each wave finishes its rollback window, set `Modules__<Module>__Enabled=false` on `src/Api` to remove that module's DI registrations, endpoints, and MassTransit consumers before terminating the monolith process.
3. **Remove the monolith host from runtime deployments:**
   In Kubernetes/production, scale the monolith Deployment to `0` replicas and delete its Service/Deployment manifests after the rollback window closes (all service-owned managed databases and persistent volumes remain attached to the standalone services without volume migration). For local Compose development, run `docker compose down` with the same `-f` and project options used to start the coexistence stack so port `5100` and backing-store containers are released. Then use `deployments/docker-compose/docker-compose.microservices.yaml` as a clean local post-cutover reference deployment.
4. **Archive and retire monolith databases:**
   Take final encrypted backups of `identity_modular_monolith`, `flight_modular_monolith`, `passenger_modular_monolith`, `booking_persist_message`, the legacy monolith EventStoreDB (authoritative pre-cutover `Booking-*` streams), and legacy MongoDB read databases (`flight_read`, `passenger_read`, `booking_read`, `booking_modular_monolith_read`). Revoke application credentials and decommission the databases only after the organization's retention window expires.
5. **Final source-tree retirement of `src/Api`:**
   `src/Api` remains in the repository during the strangler-fig phase because existing module `Integration.Test` projects and `src/Aspire/src/AppHost` still reference `Api.csproj`. Once those test fixtures are migrated to each service's standalone `Host` project (tracked as a post-cutover cleanup), remove `src/Api`, its Dockerfile, and its solution entry.

---

## 8. Validation Commands

### Automated Live Cutover & Rollback Validation (Coexistence Mode)

Starts the monolith, standalone `flight` service, and Gateway, verifies traffic hits `monolith`, flips `flight-api` to `flight` without rebuilding images, and rolls back to `monolith`:

```bash
bash scripts/validate-cutover-rollback.sh
```

### Post-Cutover Full-Microservices E2E (No Monolith Running)

Starts `gateway`, `identity`, `flight`, `passenger`, and `booking` without the monolith via `deployments/docker-compose/docker-compose.e2e.yaml` and verifies OIDC token issuance, user registration (`Identity -> RabbitMQ -> Passenger`), and flight booking (`Booking -> gRPC Flight/Passenger -> ESDB -> Mongo`):

```bash
bash scripts/run-cross-service-e2e.sh
```

> Note: `docker-compose.e2e.yaml` exercises cross-service flows without the monolith; `Gateway:MonolithDecommissioned=true` (fallback route removal returning `404`) is validated by `GatewayCutoverDecommissionTests` and by running `deployments/docker-compose/docker-compose.microservices.yaml` below.

### Local Post-Cutover Microservices Stack (Monolith Removed)

```bash
# On fresh local volumes, opt in to demo user seeding so /connect/token has an initial account:
IDENTITY_SERVICE_SEED_DEMO_USERS=true docker compose -f deployments/docker-compose/docker-compose.microservices.yaml up --build
```
