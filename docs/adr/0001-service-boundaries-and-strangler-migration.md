# 0001 — Service boundaries and strangler-fig migration

**Status:** Proposed — ARB ticket: TO BE CREATED

**Date:** 2026-12-10 · **Jira:** AB-499 (epic AB-488)

## Context

The entry point in [src/Api](../../src/Api) hosts all four modules. The code already divides business responsibilities by module, but callers, transport, state and operations must continue to work across releases while individual modules move out. The proposed changes introduce independently deployed components (T1), private service data stores (T2), and new ingress and internal network trust boundaries (T6). This Phase 0 decision does not deploy them.

## Decision

We will extract one deployable service per existing module using a strangler-fig gateway. The gateway preserves the existing public API surface and routes each module's public routes to exactly one active implementation, starting with the monolith and switching routes only after the destination service is ready. The monolith stays running for routes that have not moved. Services communicate through the contracts in [ADR 0002](0002-inter-service-communication.md) and own their state as described in [ADR 0003](0003-data-ownership-and-cutover.md).

| Service / source | Owns |
| --- | --- |
| [Identity](../../src/Modules/Identity) | User accounts, credentials, roles, sign-in and token issuance |
| [Flight](../../src/Modules/Flight) | Airports, aircraft, flight schedules and seat availability/reservations |
| [Passenger](../../src/Modules/Passenger) | Passenger profiles and passenger onboarding from Identity's user-created event |
| [Booking](../../src/Modules/Booking) | Booking lifecycle, booking event streams and booking projections; refers to flights and passengers by ID |

## Architecture

See the [target and coexistence container views](../architecture/target-architecture.md) for protocols, trust boundaries and storage. Public HTTP/OIDC paths and the externally visible Identity issuer must remain stable through the cutover. While the two Identity hosts coexist, provision the same `tempkey.jwk` and share a durable DataProtection-Keys volume with consistent application/key-ring settings. Treat both as restricted key material; never commit them, expose them at the gateway, or mount them into unrelated services. Sharing protects token validation and protected authentication state across hosts; it does not make simultaneous writes to separate identity databases safe.

## Consequences

- The migration can proceed one boundary at a time, but both old and new versions must work with the same contracts while they coexist.
- Before switching a module, validate the destination's own stores, readiness, external routes, internal gRPC destinations and event flow as applicable. Moving a public route does not by itself move background ownership or data.
- Roll back by quiescing the new writer and workers, reconciling accepted writes and consumer/projection progress, and then restoring the previous routes and ownership. Do not route writes back to stale state.

## Alternatives considered

- **Do nothing:** Keeps deployment simple, but does not provide independent releases for the four existing boundaries.
- **Big-bang replacement:** Avoids dual hosting but combines every routing, state and contract migration in one cutover, with a larger failure and rollback scope.

## NFRs

Availability SLO, latency budgets, peak traffic, and per-store RPO/RTO: **TBD — owners to confirm before ARB**. Measure the existing API as the cutover baseline and compare error rates, p95 latency and event/projection lag. Keep each worker-enabled module at one replica under [ADR 0003](0003-data-ownership-and-cutover.md).

## Security & compliance

Identity credentials/key material are sensitive; passport numbers and account/passenger identifiers are personal data. Keep internal gRPC off public ingress; application-level service authentication is an explicit [ARB follow-up](0002-inter-service-communication.md). Confirm production TLS, store/key encryption, scoped credentials and secret delivery, redaction of personal data from logs, audit trails and data residency before production approval. This record does not approve a production use of the developer signing credential.

## Cost

**TBD — owners to confirm before ARB.** Estimate the gateway, four service workloads, broker, owned stores, backups and the temporary cost of running the monolith in parallel. No new resources are provisioned by AB-499.

## Operations

The booking system maintainers own the migration decisions; production service owners, on-call roster and runbook location are **TBD — confirm before ARB**. The cutover runbook must capture route ownership, worker settings, data/checkpoint validation, rollback and signals (route errors/latency, queue depth/error queues, outbox backlog and booking projection lag).

## Policy exceptions requested

None in this record. Private gRPC without service authentication is an open security review item, not a policy exception or production approval.

## Open questions for ARB

Confirm service owners/on-call, production identity key lifecycle, internal gRPC trust model, residency and other security controls, quantitative NFRs and operating cost.
