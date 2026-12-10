# Standalone Flight

`Flight.Host` runs the existing Flight HTTP endpoints and v1 gRPC service without loading the other modules. HTTP keeps the existing Identity-issued JWT and scope checks. gRPC has no application authentication; keep its listener on the internal network.

## Run locally

From the repository root, after following the [monolith's HTTPS setup](../../../../README.md), start both hosts with Flight background processing enabled only in the standalone host:

```sh
compose=deployments/docker-compose/docker-compose.yaml
MONOLITH_FLIGHT_BACKGROUND_PROCESSING_ENABLED=false \
  docker compose -f "$compose" up --build -d eventstore booking_modular_monolith &&
FLIGHT_HOST_BACKGROUND_PROCESSING_ENABLED=true \
  docker compose -f "$compose" up --build --wait flight-service
curl --fail http://localhost:5200/health/ready
```

Alternatively, start only `postgres mongo rabbitmq` with Compose and run `dotnet run --project src/Modules/Flight/Host`. The default development connection strings point to those dependencies on localhost. Start Identity (currently available in the monolith) to acquire a token for the REST API. For the Compose issuer, follow the [monolith's HTTPS setup](../../../../README.md) and start `eventstore booking_gateway` with `MONOLITH_FLIGHT_BACKGROUND_PROCESSING_ENABLED=false`. Set `Jwt__Authority` to the token's public issuer and, if discovery is only reachable at an internal address, set `Jwt__MetadataAddress` separately. Verify both protocols against the seeded flight:

```sh
flight_id=3c5c0000-97c6-fc34-2eb9-08db322230c9
curl --fail -H "Authorization: Bearer $TOKEN" "http://localhost:5200/api/v1/flight/$flight_id"
grpcurl -plaintext -import-path src/Contracts/Grpc/Protos/v1 -proto flight.proto \
  -d "{\"Id\":\"$flight_id\"}" localhost:5201 flight.FlightGrpcService/GetById
```

Flight applies its EF migrations, seeds Postgres and MongoDB, and initializes the typed outbox on startup. It uses Postgres `flight_service` (including `persist_message`) and MongoDB `flight_service_read`. A new local Postgres volume provisions the database and its restricted role automatically. For an existing development volume, provision the new role, database and grants from [the bootstrap SQL](../../../../deployments/configs/postgres/init-databases.sql) before starting the host; do not rerun the entire initialization script. Override `PostgresOptions__ConnectionStrings__Flight`, `MongoOptions__ConnectionString`, `MongoOptions__Services__Flight__DatabaseName` and `ConnectionStrings__rabbitmq` in a deployed environment; the checked-in credentials are for local development only.

## Ownership and cutover

- The Compose profile is opt-in. With both processes running, Compose defaults to background processing **on** in the monolith and **off** in the standalone host. To switch ownership during a coordinated cutover, set `MONOLITH_FLIGHT_BACKGROUND_PROCESSING_ENABLED=false` and `FLIGHT_HOST_BACKGROUND_PROCESSING_ENABLED=true`; these set `Modules:Flight:BackgroundProcessingEnabled` in each process. Keep one replica with background processing enabled. The switch stops the outbox poller and module consumer registration; it does not disable writes or migrate data. Do not send production writes to both stores.
- The gateway still routes Flight to the monolith by default. After completing the data and outbox steps in [ADR 0003](../../../../docs/adr/0003-data-ownership-and-cutover.md), point its Flight route at `http://flight-service:5200` and configure Booking's `Grpc:FlightAddress` to use `http://flight-service:5201` on the Compose network. Roll back routing and background processing together; writes already accepted by the host need reconciliation first.
- Use `/health/live` for liveness, `/health/ready` for readiness, and the standard gRPC health API for the named Flight service. OpenTelemetry identifies the process as `Flight` and exposes Prometheus metrics at `/metrics`. To send telemetry to a collector, set `ObservabilityOptions__UseOTLPExporter=true` and `ObservabilityOptions__OTLPOptions__OTLPGrpcExporterEndpoint`.
