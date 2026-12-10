# 0020 — Publish focused BuildingBlocks packages

**Status:** Proposed — ARB ticket: TO BE CREATED

**Date:** 2026-12-10 · **Jira:** AB-500

## Context

The monolith's shared assembly brings unrelated storage engines, transport, web infrastructure and test
packages into every module. Extracted hosts need to select their own runtime dependencies. Independently
consumable libraries across modules trigger ARB T8. This implements a foundation for
[ADR 0001](0001-service-boundaries-and-strangler-migration.md) and retains the
[ADR 0004](0004-contract-versioning-and-compatibility.md) wire and persisted-name rules.

## Decision

We will build and pack focused .NET 10 libraries with separate dependency metadata and one initial
SemVer for a repository release. Booking will use EF-free project references while other monolith
modules can keep a temporary non-packable aggregate project. Hosts will register module event mappers
through scoped DI and select an event-delivery adapter; the monolith retains its existing SQL-backed
processor and HTTP headers. No new service, store, queue, or external package registry is introduced.

## Alternatives considered

- **Keep one shared package:** all services continue carrying every storage client and infrastructure adapter.
- **Copy shared helpers into extracted hosts:** creates divergent event and persistence behavior, and fixes
  would have to be carried between hosts manually.

## Architecture

```mermaid
flowchart LR
    Build[.NET SDK] -->|Pack to local filesystem| Feed[SemVer NuGet packages]
    Feed -->|Restore from local filesystem| Host[Independent host]
    Host -->|In-process DI| Core[Core dispatcher and module mappers]
    Mono[Existing monolith] -->|In-process DI| Core
    Core -->|In-process IEventDelivery in monolith| Outbox[Existing persisted delivery]
    Outbox -->|Existing authenticated PostgreSQL connection| DB[(Existing outbox)]
    Outbox -->|Existing MassTransit publish| Bus[Existing message bus]
    Host -->|In-process references| Chosen[Selected storage and host adapters]
```

See the [package dependency and consumption guide](../building-blocks.md) for the full project graph.

## NFRs

- **Availability, latency, recovery and load:** unchanged for the existing deployment. No remote
  runtime hop or durable state is added. Numerical availability/latency/RPO/RTO and peak targets
  for independently deployed services are TBD — service owners to confirm before ARB.
- **Scaling:** local build and restore scale with the development or CI machine. Runtime scaling
  and outbox ownership remain governed by [ADR 0003](0003-data-ownership-and-cutover.md).

## Security & compliance

Packages contain binaries and dependency metadata, not business data or secrets. Existing runtime
classification, residency, encryption, identity checks, credential sources and audit behavior are
unchanged. Local feed access is controlled by the developer or CI filesystem. No public publishing
or policy exception is requested.

## Cost

No new recurring hosted resources or registry spend. Packaging uses existing build compute; incremental
CI cost is TBD if packaging is later added to CI.

## Operations

The repository maintainers own this graph and the [package runbook](../building-blocks.md); no new
production on-call rotation, dashboards or alarms are needed. Roll back by reverting the project
references and deploying the previous monolith build, or pinning a consumer to the previous package set.

## Policy exceptions requested

None.

## Open questions for ARB

- Confirm independently deployed service NFR targets and ownership before approving the final migration.
- Choose an approved registry and publishing controls if distribution beyond the local feed is needed.
