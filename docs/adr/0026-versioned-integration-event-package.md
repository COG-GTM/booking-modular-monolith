# 0026 — Versioned integration-event NuGet package

**Status:** Proposed — ARB ticket: TO BE CREATED

**Date:** 2026-12-10 · **Jira:** AB-506 (epic AB-488)

## Context

[ADR 0004](0004-contract-versioning-and-compatibility.md) defines how contracts evolve while independently deployed modules and the monolith coexist. Integration events used to compile into BuildingBlocks, which couples consumers of message DTOs to the full shared infrastructure assembly. The new library is shared across modules (T8); this change adds no message flows or schemas.

## Decision

We will release the existing wire contracts as the independent SemVer package `Booking.Contracts.Messages`, starting at `1.0.0`. The monolith and future service hosts will reference an exact NuGet version. The [project](../../src/Contracts/Booking.Contracts.Messages) references only MassTransit.Abstractions and MediatR.Contracts to preserve the existing event interfaces and topology metadata. The [repo-local feed](../../nuget-feed) contains immutable package versions. All message namespaces, names and payloads stay the same. Existing queued messages keep their MassTransit URNs and existing outbox rows resolve the same stored CLR full names.

## Alternatives considered

- **Keep contracts in BuildingBlocks:** Forces unrelated infrastructure and its release cycle onto each service that consumes an event.
- **Use only a project reference:** Separates assemblies locally, but binds consuming services to a source checkout instead of an immutable package version.
- **Generate the feed in a restore bootstrap step:** Adds a separate restore prerequisite to every solution, project, CI and Docker build. Commit the small, versioned package to the local feed until there is a managed internal artifact source.

## Architecture

```mermaid
C4Container
    title Versioned integration events (build time and runtime)
    Container(source, "Contracts project", ".NET class library", "Existing event types and interfaces")
    Container(feed, "Repository-local NuGet feed", "Versioned package files", "Contains code only, no event payloads")
    Container(identity, "Identity", "Module", "Produces UserCreated")
    Container(passenger, "Passenger", "Module", "Consumes UserCreated")
    Rel(source, feed, "Publishes a new immutable version", "dotnet pack; repository write access")
    Rel(feed, identity, "Provides pinned assembly", "NuGet restore; local checkout")
    Rel(feed, passenger, "Provides pinned assembly", "NuGet restore; local checkout")
    Rel(identity, passenger, "Publishes UserCreated via existing outbox and bus", "MassTransit in-process transport today; no network hop")
```

## NFRs

This change adds no runtime service, state or network hop. Availability, latency, peak load, RPO/RTO and worker scaling remain the applicable monolith or service targets in [ADRs 0001](0001-service-boundaries-and-strangler-migration.md) and [0003](0003-data-ownership-and-cutover.md). A clean checkout can restore the exact integration-event package without a separate publish job or a feed credential.

## Security & compliance

The package contains source-derived definitions only, not actual personal data, credentials or secrets. Git repository access controls and reviewed changes govern its publication; NuGet maps this package ID to the local feed only. The data classification (including personal data in `UserCreated`), transit, storage, access control, audit and residency requirements of runtime events are unchanged. There is no new network trust boundary, data store or policy exception.

## Cost

Estimated incremental recurring infrastructure spend: **$0/month**. The feed is a directory in the existing repository; it does not require an artifact server, gateway, subscription or runtime resource.

## Operations

Booking maintainers own the package and the [release and compatibility instructions](../integration-event-contracts.md). There is no new on-call rotation or dashboard. Use existing outbox and consumer logs to investigate a rollout; roll back the affected host to its prior package pin and preserve any previously published schema until queues and outboxes drain.

## Policy exceptions requested

None.

## Open questions for ARB

- When should the repository-local feed move to the organization's managed package registry?
