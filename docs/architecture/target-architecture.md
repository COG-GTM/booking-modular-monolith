# Microservices Architecture & Cutover Topology

**Status:** Proposed — AB-488 (updated in AB-505). See the [architecture decisions](../adr/README.md) and the [Cutover, Rollback & Monolith Decommission Runbook](../runbooks/microservices-cutover-and-rollback.md).

## Post-cutover target state (monolith decommissioned)

After Wave 5 completes (`deployments/docker-compose/docker-compose.microservices.yaml`, Gateway `ASPNETCORE_ENVIRONMENT=microservices` with `Gateway:MonolithDecommissioned=true`), the monolith host (`src/Api`) is removed and the YARP Gateway serves 100% of public traffic from the four standalone services:

```mermaid
flowchart LR
    Client["API / OIDC clients"]
    Gateway["YARP Gateway (:5100)<br/>MonolithDecommissioned=true<br/>JWT, CORS, Rate Limit, CorrelationId"]
    Identity["Identity Host (:8080)<br/>Duende IdentityServer + Accounts"]
    Flight["Flight Host (:5202 HTTP / :5203 gRPC)<br/>Airports, Aircraft, Flights, Seats"]
    Passenger["Passenger Host (:5200 HTTP / :5201 gRPC)<br/>Passenger Profiles & Onboarding"]
    Booking["Booking Host (:8080)<br/>Reservations & Projections"]
    Bus[("RabbitMQ<br/>MassTransit")]
    IdentityStore[("PostgreSQL<br/>identity_service")]
    FlightStore[("PostgreSQL flight_service<br/>MongoDB flight_service_read")]
    PassengerStore[("PostgreSQL passenger_service<br/>MongoDB passenger_service_read")]
    BookingStore[("EventStoreDB<br/>PG booking_host_outbox<br/>MongoDB booking_host_read")]

    Client -->|"HTTP(S): OIDC / Bearer JWT"| Gateway
    Gateway -->|"/connect/*, /.well-known/*<br/>/api/v1/identity/*"| Identity
    Gateway -->|"/api/v1/flight/*"| Flight
    Gateway -->|"/api/v1/passenger/*"| Passenger
    Gateway -->|"/api/v1/booking/*"| Booking
    Booking -->|"Private gRPC :5203<br/>(no service auth; ARB follow-up)"| Flight
    Booking -->|"Private gRPC :5201<br/>(no service auth; ARB follow-up)"| Passenger
    Identity -->|"AMQP: UserCreated"| Bus
    Bus -->|"AMQP: UserCreated"| Passenger
    Booking -->|"AMQP: BookingCreated"| Bus
    Flight -->|"AMQP: Flight*/Seat*/Airport*/Aircraft*"| Bus
    Passenger -->|"AMQP: PassengerCreated / RegistrationCompleted"| Bus
    Identity -->|"SQL: identity_service_user"| IdentityStore
    Flight -->|"SQL + Mongo: flight_service_user"| FlightStore
    Passenger -->|"SQL + Mongo: passenger_service_user"| PassengerStore
    Booking -->|"ESDB + SQL + Mongo: booking_host_user"| BookingStore
```

Each service owns private databases and credentials; message persistence (outbox/inbox) is private per host. Unknown routes return `404` at the gateway once `Gateway:MonolithDecommissioned=true` removes the legacy `monolith` cluster and fallback routes.

## Coexistence during strangler-fig cutover (Waves 1–4)

```mermaid
flowchart LR
    Client["Clients"] -->|"HTTP(S) / stable routes & issuer"| Gateway["YARP Gateway (:5100)"]
    Gateway -->|"Unmigrated routes (cluster: monolith)"| Monolith["Monolith (src/Api)<br/>Modules:*:BackgroundProcessingEnabled<br/>Modules:*:Enabled"]
    Gateway -->|"Migrated routes & optional<br/>X-Canary-Route reads"| Hosts["Standalone Service Hosts<br/>(Passenger, Flight, Booking, Identity)"]
    Monolith <-->|"AMQP (single active owner/module)"| Bus[("RabbitMQ")]
    Hosts <-->|"AMQP (single active owner/module)"| Bus
    Monolith -->|"Owner credentials"| Old[("Monolith DBs<br/>*_modular_monolith")]
    Hosts -->|"Owner credentials"| New[("Private Service DBs<br/>*_service / booking_host_*")]
```

## Wave-by-wave cutover & rollback flow

```mermaid
stateDiagram-v2
    [*] --> AllOnMonolith: Gateway routes 100% to monolith
    AllOnMonolith --> Wave1_Passenger: Flip passenger-api + Grpc:PassengerAddress
    Wave1_Passenger --> AllOnMonolith: Rollback Wave 1
    Wave1_Passenger --> Wave2_Flight: Flip flight-api + Grpc:FlightAddress
    Wave2_Flight --> Wave1_Passenger: Rollback Wave 2
    Wave2_Flight --> Wave3_Booking: Drain ESDB/outbox + flip booking-api
    Wave3_Booking --> Wave2_Flight: Rollback Wave 3
    Wave3_Booking --> Wave4_Identity: Shared tempkey.jwk + flip OIDC/identity-api
    Wave4_Identity --> Wave3_Booking: Rollback Wave 4
    Wave4_Identity --> Wave5_Decommissioned: MonolithDecommissioned=true + remove monolith host
    Wave5_Decommissioned --> [*]
```

See the [Cutover, Rollback & Monolith Decommission Runbook](../runbooks/microservices-cutover-and-rollback.md) for the exact backfill, handover, verification, and rollback steps for each wave.
