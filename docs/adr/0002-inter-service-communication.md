# 0002 — Use gRPC for synchronous calls and RabbitMQ for events

**Status:** Proposed — ARB ticket: TO BE CREATED

**Date:** 2026-12-10 · **Jira:** AB-499

## Context

[CreateBooking](../../src/Modules/Booking/src/Booking/Features/CreatingBook/V1/CreateBooking.cs) calls Flight for flight and seat operations and Passenger for passenger lookup. Identity publishes `UserCreated` and Passenger handles it via [RegisterNewUserHandler](../../src/Modules/Passenger/src/Identity/Consumers/RegisteringNewUser/V1/RegisterNewUser.cs). [SharedInfrastructureExtensions](../../src/Api/src/Extensions/SharedInfrastructureExtensions.cs) selects MassTransit's in-memory transport today. [BuildingBlocks.MassTransit](../../src/BuildingBlocks/MassTransit/Extensions.cs) already supports RabbitMQ via `ConnectionStrings:rabbitmq` or the `RabbitMqOptions` fallback, but the in-memory bus cannot transmit between hosts.

## Decision

We will keep synchronous Booking → Flight and Booking → Passenger calls on private gRPC endpoints, and use RabbitMQ via MassTransit for existing and future integration events. During coexistence, participating publishers and consumers on both the monolith and extracted hosts use the same RabbitMQ transport/topology; the gateway is not in the internal gRPC or event path. gRPC remains unauthenticated at the application level for this migration, with workload identity and the production trust model deferred to ARB; service-host PRs will not add gRPC authentication. Keep the gRPC listeners inaccessible from public ingress and scope broker access to authorized hosts.

| Publisher | Existing integration events |
| --- | --- |
| Identity | `UserCreated` (consumed by Passenger) |
| [BookingEventMapper](../../src/Modules/Booking/src/BookingEventMapper.cs) | `BookingCreated` |
| [FlightEventMapper](../../src/Modules/Flight/src/FlightEventMapper.cs) | `FlightCreated`, `FlightUpdated`, `FlightDeleted`, `AirportCreated`, `AircraftCreated`, `SeatCreated`, `SeatReserved` |
| [PassengerEventMapper](../../src/Modules/Passenger/src/PassengerEventMapper.cs) | `PassengerCreated`, `PassengerRegistrationCompleted` |

## Consequences

- Service endpoints must preserve RPC identity and schema ([ADR 0004](0004-contract-versioning-and-compatibility.md)). Validate real HTTP/2 calls before moving routes. Do not assume retrying a mutating RPC such as seat reservation is safe unless its idempotency is established.
- Passenger onboarding is eventually consistent. Keep async handlers safe under broker redelivery, and monitor error queues, retry activity and lag. Audit outstanding outbox/queue work when switching owners ([ADR 0003](0003-data-ownership-and-cutover.md)).
- Treat `UserCreated` as sensitive in transit and in queues/error queues: it includes a name and passport number. Avoid logging its payload.

## Alternatives considered

- **Keep the in-memory transport:** Suitable for one process, not for event delivery across the coexisting hosts.
- **Replace gRPC and events with REST calls:** Adds unnecessary contract churn and couples Identity registration to Passenger availability.
