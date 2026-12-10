# Target microservices architecture

**Proposed — AB-499 / AB-488.** This is the intended end state, not the topology deployed by this ticket. See the [architecture decisions](../adr/README.md).

## Target state

```mermaid
flowchart LR
    Client["API / OIDC clients"]
    Gateway["Gateway<br/>Stable public routes and Identity issuer"]
    Identity["Identity<br/>Accounts and token issuance"]
    Flight["Flight<br/>Flights and seat reservations"]
    Passenger["Passenger<br/>Profiles and onboarding"]
    Booking["Booking<br/>Reservations and projections"]
    Bus[("RabbitMQ<br/>MassTransit")]
    IdentityStore[("Identity<br/>PostgreSQL")]
    FlightStore[("Flight<br/>PostgreSQL + MongoDB")]
    PassengerStore[("Passenger<br/>PostgreSQL + MongoDB")]
    BookingStore[("Booking<br/>EventStoreDB + MongoDB")]

    Client -->|"HTTPS: OIDC or API bearer token"| Gateway
    Gateway -->|"HTTP(S): OIDC endpoints; bearer-authenticated POST /api/v1.0/identity/register-user"| Identity
    Gateway -->|"HTTP(S): API with bearer token"| Flight
    Gateway -->|"HTTP(S): API with bearer token"| Passenger
    Gateway -->|"HTTP(S): API with bearer token"| Booking
    Booking -->|"Private gRPC: flight & seats; no service auth yet"| Flight
    Booking -->|"Private gRPC: passenger lookup; no service auth yet"| Passenger
    Identity -->|"AMQP: UserCreated; broker credentials"| Bus
    Bus -->|"AMQP: UserCreated; broker credentials"| Passenger
    Booking -->|"AMQP: BookingCreated; broker credentials"| Bus
    Flight -->|"AMQP: FlightCreated, FlightUpdated, FlightDeleted<br/>AirportCreated, AircraftCreated, SeatCreated, SeatReserved<br/>Broker credentials"| Bus
    Passenger -->|"AMQP: PassengerCreated, PassengerRegistrationCompleted<br/>Broker credentials"| Bus
    Identity -->|"SQL: owner credentials"| IdentityStore
    Flight -->|"SQL / MongoDB: owner credentials"| FlightStore
    Passenger -->|"SQL / MongoDB: owner credentials"| PassengerStore
    Booking -->|"EventStore gRPC / MongoDB: owner credentials"| BookingStore
```

The data stores shown are new and private to their owners. Message persistence is also private to each host and omitted here for clarity. RabbitMQ is the shared transport, not a shared application database. Internal gRPC bypasses the gateway and is never exposed by it; production service authentication is an ARB follow-up.

## Coexistence during extraction

```mermaid
flowchart LR
    Client["Clients"] -->|"HTTPS / stable routes"| Gateway["Gateway"]
    Gateway -->|"HTTP(S): routes not yet moved"| Monolith["Running monolith"]
    Gateway -->|"HTTP(S): migrated routes"| Hosts["Extracted service hosts"]
    Monolith <-->|"AMQP: broker credentials"| Bus[("RabbitMQ")]
    Hosts <-->|"AMQP: broker credentials"| Bus
    Monolith -->|"Owner credentials"| Old[("Existing monolith stores")]
    Hosts -->|"Owner credentials"| New[("New private service stores")]
```

When Booking and its dependencies are on different hosts, configure Booking's private gRPC addresses to reach the active Flight and Passenger endpoints. The route switch and the [background-processing handover](../adr/0003-data-ownership-and-cutover.md) are coordinated but independent controls. During an Identity move, retain its public issuer and provision shared key material as described in [ADR 0001](../adr/0001-service-boundaries-and-strangler-migration.md).
