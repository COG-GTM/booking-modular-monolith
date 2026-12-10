# Standalone Flight

`Flight.Host` runs the existing Flight HTTP endpoints and v1 gRPC service without loading the other modules. HTTP keeps the existing Identity-issued JWT and scope checks. gRPC has no application authentication; keep its listener on the internal network.

## Run locally

From the repository root, after following the [monolith's HTTPS setup](../../../../README.md), start the opt-in Flight host for a side-by-side smoke test. Leave the Compose defaults in place: the monolith continues serving production paths with its Flight worker on, and the standalone host starts with Flight background processing off.

```sh
compose=deployments/docker-compose/docker-compose.yaml
docker compose -f "$compose" up --build --wait eventstore booking_gateway flight-service
curl --fail http://localhost:5202/health/ready
```

Alternatively, start only `postgres mongo rabbitmq` with Compose and run `dotnet run --project src/Modules/Flight/Host`. The default development connection strings point to those dependencies on localhost. Set `Modules__Flight__BackgroundProcessingEnabled=false` when smoke-testing alongside the monolith. To test standalone writes and publication, use an isolated development stack without a monolith serving Flight traffic. Start Identity (currently available in the monolith) to acquire a token for the REST API. Set `Jwt__Authority` to the token's public issuer and, if discovery is only reachable at an internal address, set `Jwt__MetadataAddress` separately. Verify both protocols with read-only requests against the seeded flight:

```sh
flight_id=3c5c0000-97c6-fc34-2eb9-08db322230c9
curl --fail -H "Authorization: Bearer $TOKEN" "http://localhost:5202/api/v1/flight/$flight_id"
grpcurl -plaintext -import-path src/Contracts/Grpc/Protos/v1 -proto flight.proto \
  -d "{\"Id\":\"$flight_id\"}" localhost:5203 flight.FlightGrpcService/GetById
```

Flight applies its EF migrations, seeds Postgres and MongoDB, and initializes the typed outbox on startup. It uses Postgres `flight_service` (including `persist_message`) and MongoDB `flight_service_read`. A new local Postgres volume provisions the database and its restricted role automatically. For an existing development volume, provision the new role, database and grants from [the bootstrap SQL](../../../../deployments/configs/postgres/init-databases.sql) before starting the host; do not rerun the entire initialization script. Override `PostgresOptions__ConnectionStrings__Flight`, `MongoOptions__ConnectionString`, `MongoOptions__Services__Flight__DatabaseName` and `ConnectionStrings__rabbitmq` in a deployed environment; the checked-in credentials are for local development only.

## Ownership and cutover

- Keep the monolith's Flight worker enabled while either the gateway Flight route or Booking's Flight gRPC client can still send writes there. Each poller handles only its own store, including local Mongo projection commands. Flight currently has no RabbitMQ consumers; if added, the two hosts would compete for any shared Flight queue, despite having separate inboxes. The switch gates both the local poller and that module's consumer registration. It does not block writes or migrate data.
- For cutover, pause Flight writes through both HTTP and gRPC, wait for in-flight requests, and drain or explicitly account for the monolith's pending outbox and projection work. Follow [ADR 0003](../../../../docs/adr/0003-data-ownership-and-cutover.md) to migrate and validate the final data. With writes still paused, apply `MONOLITH_FLIGHT_BACKGROUND_PROCESSING_ENABLED=false` to the monolith and verify the worker stopped; then apply `FLIGHT_HOST_BACKGROUND_PROCESSING_ENABLED=true` to one standalone replica.
- Point the gateway's Flight route at `http://flight-service:5202` and set Booking's `Grpc:FlightAddress` to `http://flight-service:5203` (`BOOKING_FLIGHT_GRPC_ADDRESS` for Booking in Compose). Verify both destinations and the worker before resuming writes. Roll back under the same write pause and reconcile writes accepted by the host before restoring the monolith as writer.
- Use `/health/live` for liveness, `/health/ready` for readiness, and the standard gRPC health API for the named Flight service. OpenTelemetry identifies the process as `flight-service` and exposes Prometheus metrics at `/metrics`. To send telemetry to a collector, set `ObservabilityOptions__UseOTLPExporter=true` and `ObservabilityOptions__OTLPOptions__OTLPGrpcExporterEndpoint`.
