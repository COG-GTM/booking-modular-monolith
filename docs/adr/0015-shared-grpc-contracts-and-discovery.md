# 0015 — Share Flight and Passenger gRPC contracts and discover their endpoints

- **Status:** Proposed
- **Date:** 2026-12-10
- **Jira:** AB-494 (epic AB-488)
- **ARB ticket:** TO BE CREATED
- **Authors:** AB-494 contributors
- **Owning team:** Booking system maintainers; production service owners TBD
- **Related ADRs:** [0001](0001-service-boundaries-and-strangler-migration.md), [0002](0002-inter-service-communication.md), [0003](0003-data-ownership-and-cutover.md), [0004](0004-contract-versioning-and-compatibility.md)

## Context

Booking makes synchronous Flight and Passenger calls. The copied client schemas had different proto package names from the providers, so their calls used different RPC paths. Independently deployed callers also need discoverable, bounded, observable HTTP/2 connections.

**ARB triggers:** T4 (shared cross-domain schema), T6 (network addressing/readiness for cross-process calls), T8 (new shared contracts package).

## Decision

We will generate clients, server bases and messages once in the versioned [Booking.Grpc.Contracts](../../src/Contracts/Grpc/Booking.Grpc.Contracts.csproj) package. V1 preserves the published provider packages `flight` and `passenger` and all field numbers; future breaking changes must ship alongside v1 under a new wire identity. Booking configures the two upstreams independently, with Aspire configuration or DNS resolving their addresses. Unary calls use a single deadline across attempts; only read methods retry `Unavailable` (three total attempts). Flight and Passenger expose standard, named gRPC health checks, and Booking probes both for readiness without including itself in the provider checks.

## Alternatives considered

| Alternative | Why rejected |
| --- | --- |
| Do nothing | Independent copies already diverged at the wire level. |
| Generate the same messages separately in each module | Produces multiple .NET definitions of the same generated types in the co-hosted process. |
| Retry every RPC as HTTP | Does not reliably observe gRPC status; replaying `ReserveSeat` after an ambiguous failure is unsafe. |

## Architecture

```mermaid
C4Container
    title AB-494 gRPC boundary (co-hosted today, independently addressable at extraction)
    System_Boundary(bookingSystem, "Booking system") {
        Container(booking, "Booking", ".NET", "Caller and upstream readiness")
        Container(flight, "Flight", ".NET", "Flight and seat RPCs; reports MongoDB and PostgreSQL readiness")
        Container(passenger, "Passenger", ".NET", "Passenger RPCs; reports MongoDB readiness")
        Component(contracts, "Booking.Grpc.Contracts v1", "Protobuf / .NET package", "Build-time dependency; not deployed on its own")
        Component(discovery, "Endpoint resolution", "Aspire configuration / DNS", "Resolves logical names or direct addresses")
    }
    Rel(booking, flight, "gRPC/HTTP2 + health; TLS by URL scheme; no app-level auth")
    Rel(booking, passenger, "gRPC/HTTP2 + health; TLS by URL scheme; no app-level auth")
    Rel(booking, discovery, "Local configuration or DNS; no app credentials")
    Rel(booking, contracts, "Build-time project reference")
    Rel(flight, contracts, "Build-time project reference")
    Rel(passenger, contracts, "Build-time project reference")
```

## Configuration and operations

- The monolith resolves `https://flight` and `https://passenger` to its own HTTPS listener. The AppHost injects its allocated HTTPS endpoint through `Services__flight__https__0` and `Services__passenger__https__0`. When running outside Aspire, trust the local development certificate.
- The Docker monolith uses a dedicated cleartext HTTP/2 listener bound to container loopback for co-hosted calls. The listener is not published; the Compose public HTTP and HTTPS ports remain unchanged.
- Cluster deployments can set `Grpc__FlightAddress` and `Grpc__PassengerAddress` to HTTPS DNS URIs (for example, `https://flight.booking.svc.cluster.local:443`) without separate discovery entries. The name must match a trusted server certificate. Plain `http://` requires a dedicated cleartext HTTP/2 listener and should be limited to environments where that transport is explicitly appropriate. There is no TLS-to-cleartext fallback.
- `Grpc__Deadline` defaults to 5 seconds per business RPC including retries; `Grpc__HealthDeadline` defaults to 2 seconds for the two parallel health calls. `/health/ready` returns 503 when either upstream is unavailable and is distinct from liveness. Provider probes may use the standard `grpc.health.v1.Health/Check` RPC with the provider's full service name.
- Cut over one address at a time after confirming readiness and real reads. Roll back by restoring the previous address once writers and data are reconciled per [ADR 0003](0003-data-ownership-and-cutover.md). Observe gRPC status, latency and readiness, not just TCP connectivity. On-call rotation, dashboard/alert links and the cutover runbook location are **TBD — owner to confirm before ARB**.

## Non-functional requirements

Availability SLO, p95 target, peak load and store RPO/RTO are **TBD — owners to confirm before ARB**. The RPC deadlines bound individual calls, not the end-to-end booking workflow. This change does not add persistence or change scaling constraints, retention or background ownership.

## Security & compliance

Passenger identifiers/profile fields are personal data. Use trusted TLS for environments carrying production data; TLS does not authenticate Booking to the provider. Application-level service authentication remains the [ADR 0002](0002-inter-service-communication.md) ARB follow-up. Keep gRPC and health on private service networks and do not expose them through public gateway routes. No new secrets, storage, encryption-at-rest changes, residency changes or policy exceptions are introduced. Production certificate issuance/rotation, audit logging/redaction and residency controls remain for ARB confirmation.

## Cost

No new infrastructure or recurring vendor charge is introduced by this change. Measure health-probe and retry traffic during coexistence before sizing extractable services.

## Policy exceptions requested

None. The unauthenticated service boundary remains an open production security decision, not an approved exception.

## Consequences and open questions

Central generation prevents contract drift, but coupled releases still require wire compatibility across rollouts. A failed `ReserveSeat` call may have committed; Booking does not replay it automatically. Confirm production service certificates and network controls, SLOs, traffic, and operational owners before merging the epic to main.
