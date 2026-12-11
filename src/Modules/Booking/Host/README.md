# Booking Host

This host uses the existing Booking module and requires no Flight, Passenger, or Identity module assembly. Flight and Passenger may initially run in the monolith and are reached over the shared v1 gRPC contracts. The HTTP endpoint is `POST /api/v1/booking` and still requires a bearer token with the configured API scope.

## Run locally

From the repository root, run the opt-in Compose overlay (requires the local monolith development certificate):

```sh
docker compose -f deployments/docker-compose/docker-compose.yaml \
  -f deployments/docker-compose/docker-compose.booking.yaml \
  up --build -d booking-host booking_gateway
curl -fsS http://localhost:5106/health
curl -fsS http://localhost:5106/health/ready
```

The overlay keeps the public gateway on port 5100, switches Booking routing to the new host and disables the monolith's Booking workers; monolith Flight, Identity, and Passenger routing remains unchanged. Port 5106 is bound to loopback for local diagnostics. Compose initializes a new PostgreSQL outbox database and EventStoreDB instance and uses a distinct MongoDB database on the local Mongo server. Persistent volumes preserve both EventStoreDB streams and their subscription checkpoint across restarts.

For a standalone process use `dotnet run --project src/Modules/Booking/Host --urls http://localhost:5106` and provide the following settings with environment variables or a host configuration file:

| Configuration key | Purpose |
| --- | --- |
| `ConnectionStrings:booking-persist-message` | Pre-provisioned PostgreSQL outbox database (e.g. `booking_host_outbox`); the role must own that database's schema |
| `ConnectionStrings:mongo`, `MongoOptions:Services:Booking:DatabaseName` | MongoDB connection and host-owned read database; defaults to `booking_host_read` |
| `ConnectionStrings:eventstore` or `EventStoreOptions:ConnectionString` | Connection to the host-owned ESDB. Readiness probes `/health/live` on the direct node or configured gossip seeds and succeeds if any responds with success. `ConnectionStrings:eventstore` takes precedence. |
| `ConnectionStrings:rabbitmq` | RabbitMQ connection URI |
| `Grpc:FlightAddress`, `Grpc:PassengerAddress` | Absolute HTTP(S) endpoints or service names; for service discovery configure `Services:flight:https:0` and `Services:passenger:https:0` (or the matching HTTP scheme) |
| `Jwt:Authority`, `Jwt:Audience`, `Jwt:MetadataAddress` | Public token issuer, required API scope/audience, optional internal discovery address |
| `ObservabilityOptions` | OpenTelemetry traces, metrics and logs; enable OTLP export and set its endpoint for your collector |
| `Modules:Booking:BackgroundProcessingEnabled` | Enables the outbox worker, all-stream projection subscription and module consumer registrations; default `true` |

## Cutover

The overlay is a fresh-data demo, not a live migration or rollback. Before routing existing traffic, follow [ADR 0003](../../../../docs/adr/0003-data-ownership-and-cutover.md) for stream migration, Mongo rebuild, outbox drain and reconciliation. Keep one active worker replica, disable old Booking background processing before enabling it in the new host for the same workload, and route Booking writes to only one host. Use a private network for unauthenticated gRPC pending ARB review.
