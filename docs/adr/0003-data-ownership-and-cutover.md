# 0003 — Own storage per service and hand over processing explicitly

**Status:** Proposed — ARB ticket: TO BE CREATED

**Date:** 2026-12-10 · **Jira:** AB-499

## Context

The monolith's [default configuration](../../src/Api/src/appsettings.json) uses PostgreSQL databases `identity_modular_monolith`, `flight_modular_monolith`, `passenger_modular_monolith` and `persist_message`; Flight, Passenger and Booking read models use the configured MongoDB database `booking_modular_monolith_read`, and Booking stores its event streams in EventStoreDB. Sharing those stores with extracted hosts would couple their lifecycle to the monolith. Running background processors side by side also risks duplicate processing: the outbox pollers have no row locking and Booking's EventStoreDB `$all` subscription is single-consumer.

## Decision

We will give each extracted service new, private databases and credentials, never the monolith databases. No service queries, joins, or writes another service's databases; it uses the owning service's API or published events. In every host, including the monolith, `Modules:<Module>:BackgroundProcessingEnabled` gates that module's outbox worker, its MassTransit consumers and, for Booking, its EventStoreDB `$all` subscription. Run at most one worker-enabled replica per module across the coexistence deployment; the switch, not outbox locking, selects the owner.

| Service | Private storage |
| --- | --- |
| Identity | PostgreSQL for identities, roles and credentials |
| Flight | PostgreSQL for flight data; MongoDB for Flight read models |
| Passenger | PostgreSQL for passenger data; MongoDB for Passenger read models |
| Booking | Dedicated EventStoreDB for Booking streams; MongoDB for Booking read models |

Each host owns its message persistence (outbox/inbox as applicable); it does not reuse the monolith's `persist_message` database. Physical infrastructure may be shared only if the logical stores and credentials remain isolated; Booking's EventStoreDB scope must preserve private streams and projection checkpoints.

## Consequences

- Before enabling module-by-module handover, isolate persisted work as well as worker registration. The monolith's [`ProcessAllAsync`](../../src/BuildingBlocks/PersistMessageProcessor/PersistMessageProcessor.cs) dispatches all non-processed messages in its store, including outbox and internal-command work, without filtering by module. While the monolith shares a store across modules, the switch alone cannot stop another module's worker from processing that work. Use per-module persist-message stores or add module-filtered processing in the monolith before relying on the switch; extracted hosts keep their own private stores.
- Provision and validate new stores before switching routes. For populated environments, backfill or replay into the new owner via an explicit migration, validate state and projection progress, and reconcile the final delta before transferring writes. A one-time controlled migration is not runtime cross-service database access.
- When migrating Booking to a new EventStoreDB, do not copy the source `CheckpointStored` position: the [`$all` subscription](../../src/BuildingBlocks/EventStoreDB/Subscriptions/EventStoreDBSubscriptionToAll.cs) checkpoints a commit position local to its database. Rebuild the read model from the destination's beginning, or resume at a verified destination position that matches the migrated read model's progress. Before replay, make [`BookingProjection.Apply`](../../src/Modules/Booking/src/BookingProjection.cs) idempotent by matching or upserting on the stable booking ID (`BookId`). It currently looks up the event's booking ID in the separately generated MongoDB row `Id`, so reprocessing the event can insert a duplicate row.
- Start the new host with workers off. Pause writes for the affected module during handover, drain or account for pending messages, disable its workers on the old host and verify they stopped, then enable them on one new replica. Never enable both to bridge a transition. Switch write traffic only when the destination can take ownership; use the same one-owner invariant during rollback.
- The switch prevents overlapping workers, not broker redelivery, duplicate requests or concurrent foreground writes. Keep consumers safe under retry and ensure gateway and internal destinations route writes to the active owner.

## Alternatives considered

- **Reuse monolith databases:** Simpler initial deployment, but couples schemas, introduces competing writers, and prevents independent rollback.
- **Use outbox row locking to run both worker sets:** Would not coordinate input consumers or Booking's single-consumer subscription, and would not establish data ownership.
