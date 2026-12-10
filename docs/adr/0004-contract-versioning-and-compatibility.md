# 0004 — Evolve public, gRPC and event contracts compatibly

**Status:** Proposed — ARB ticket: TO BE CREATED

**Date:** 2026-12-10 · **Jira:** AB-499

## Context

The monolith and independently deployed services will run different versions during a rollout or rollback. The event DTOs in [BuildingBlocks/Contracts/EventBus.Messages](../../src/BuildingBlocks/Contracts/EventBus.Messages) compile in [BuildingBlocks.csproj](../../src/BuildingBlocks/BuildingBlocks.csproj); they are not currently a separately versioned package. Booking generates clients from its [local proto files](../../src/Modules/Booking/src/GrpcClient/Protos); Flight and Passenger generate services from their [Flight](../../src/Modules/Flight/src/GrpcServer/Protos) and [Passenger](../../src/Modules/Passenger/src/GrpcServer/Protos) copies. The client copies currently declare `bookingFlight` and `bookingPassenger` while the servers declare `flight` and `passenger`; matching fields alone does not establish matching RPC paths.

## Decision

We will preserve the existing versioned public HTTP API and evolve gRPC and integration events additively within a major version. Providers own the authoritative proto definitions and producers own event schemas. Before extracting a gRPC endpoint, make Booking generate clients against matching provider wire identities (package, service and method names) and prove interoperability; do not silently rename a published RPC identity. Use a distinct major version alongside the original for breaking changes, then retire the original only when no deployed caller, rollback candidate or unread event needs it.

## Compatibility rules

- **HTTP:** Preserve published version routes, request/response shapes and semantics at the gateway. Add optional fields and capabilities within the same version; introduce a separate versioned route for breaking changes.
- **Protobuf:** Add optional or default-safe fields only. Preserve field numbers, types, names used by JSON consumers, meanings and RPC signatures. Never reuse removed tag numbers or names; reserve both in the schema. Expose breaking RPCs under a new versioned package or service while retaining the old endpoint. Keep caller stubs generated from the reviewed provider contract; prevent copied definitions from drifting.
- **Events:** Preserve MassTransit message type identity (including namespace/name) and payload meaning; add only optional fields with safe behavior when absent. Consumers ignore unknown fields and accept earlier messages. For breaking changes use a new versioned event type and retain the old path until all subscribers migrate and old queue/outbox messages are drained. If both versions represent one business event, ensure migration does not apply it twice.
- **Persisted EventStoreDB events:** Keep event type names and namespaces stable, or register aliases for existing stored names in [`EventTypeMapper`](../../src/BuildingBlocks/EventStoreDB/Events/EventTypeMapper.cs) before reading or replaying old streams. The default stored name derives from the fully qualified type name, and the `$all` subscription skips events it cannot resolve when `IgnoreDeserializationErrors` is enabled (the default). Verify old stored events still deserialize and reach projections during replay.
- **Rollout:** Test previous/current producer and consumer combinations in both directions where they may coexist, including monolith-to-service and service-to-monolith gRPC calls and older queued events. Deploy readers/capabilities before writers start depending on them. Record deprecation and verify remaining consumers, backlog and rollback support before removal.

## Consequences

Contract changes must be reviewed with producers and consumers, and a breaking change requires operating overlapping contracts for a time. A shared source directory alone does not enforce compatibility between deployed versions.

## Alternatives considered

- **Lockstep upgrades of all hosts:** Breaks independent releases and can make rollback unsafe while mixed versions are deployed.
- **New contract for every edit:** Produces avoidable parallel routes and message types for compatible additions.
