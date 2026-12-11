# 0010 — YARP API gateway as the single public ingress

- **Status:** Proposed
- **Date:** 2026-12-10
- **ARB ticket:** TO BE CREATED
- **Authors:** Devin (AB-489, epic AB-488)
- **Owning team:** TBD — owner to confirm before ARB
- **Related ADRs:** [0001](0001-service-boundaries-and-strangler-migration.md), [0002](0002-inter-service-communication.md), [0003](0003-data-ownership-and-cutover.md)

## Context

[ADR 0001](0001-service-boundaries-and-strangler-migration.md) moves modules out of the monolith behind a strangler-fig gateway that keeps the public API and the Identity issuer stable. Until now clients called the monolith ([src/Api](../../src/Api)) directly, so moving any route would have changed client URLs. `Yarp.ReverseProxy` was referenced by BuildingBlocks but no gateway existed.

This change adds a deployable gateway host ([src/Gateway](../../src/Gateway)) in front of the monolith, wired into docker-compose and Aspire. It becomes the public ingress and validates bearer tokens at the edge.

ARB triggers: T1 (new deployable service: `Gateway`), T6 (new public ingress; JWT validation, CORS and rate limiting move to the edge; in docker-compose the token issuer becomes the gateway URL `http://localhost:5100`). T8 (shared platform component in front of every module's public routes).

## Decision

We will run a YARP-based ASP.NET Core gateway as the single public ingress. Routes and clusters live in the `ReverseProxy` configuration section and start with every route on the `monolith` cluster: `/connect/*` and `/.well-known/*` (anonymous), `/api/{version}/{identity|flight|passenger|booking}/*` (one route per module, `ApiScope` policy), an `/api/*` fallback (`ApiScope`) and a `/*` fallback (anonymous). Every route forwards the original `Host` so OIDC discovery, OpenAPI `servers` and other generated URLs advertise the gateway, not the internal destination. Moving a module is a configuration change: point `ReverseProxy:Routes:<module>-api:ClusterId` at a new cluster and add its destination. Changes to `appsettings*.json` are reloaded by YARP without a restart; environment-variable overrides (as in docker-compose) take effect when the gateway container is recreated, with no image rebuild. Rollback is the reverse edit. The gateway reuses `BuildingBlocks.Jwt.AddJwt()` (same issuer, audience and `ApiScope` policy as the monolith), applies one CORS policy and a fixed-window rate limiter partitioned by token `sub` or client IP, normalises the `correlationId` header to a GUID, propagates W3C `traceparent` through OpenTelemetry, and logs one line per request with route, cluster and destination. Downstream hosts keep validating tokens (defence in depth). Internal gRPC is not routed through the gateway ([ADR 0002](0002-inter-service-communication.md)).

## Alternatives considered

| Alternative | Pros | Cons | Why rejected |
| --- | --- | --- | --- |
| Do nothing (clients call the monolith) | No new hop | Each extraction changes client URLs and issuer; no central auth/CORS/rate limiting | Blocks the strangler-fig plan in ADR 0001 |
| Managed / third-party gateway (NGINX, Envoy, cloud API gateway) | Mature, feature rich | New vendor/runtime (T3/T7); cannot reuse `BuildingBlocks.Jwt` policies; separate config language | YARP is already a dependency and keeps auth rules in .NET with the monolith's policies |
| Pass-through gateway (no auth at the edge) | Simplest proxy | Unauthenticated traffic reaches every backend; each new service must re-implement edge concerns | Ticket requires centralised JWT validation, CORS and rate limiting |

## Architecture

```mermaid
C4Container
    title Gateway as single ingress (Phase 1)
    Person(client, "API client")
    System_Boundary(b, "booking-modular-monolith") {
        Container(gw, "Gateway", "ASP.NET Core 10 + YARP 2.3", "Public ingress: JWT validation, CORS, rate limiting, correlation and trace propagation, config-driven routing")
        Container(api, "Monolith API", "ASP.NET Core 10", "Identity (Duende IdentityServer), Flight, Passenger, Booking")
        Container(svc, "Extracted module service", "ASP.NET Core 10", "Future destination for one module's routes")
        ContainerDb(stores, "Module stores", "Postgres / Mongo / EventStoreDB", "Unchanged by this ADR")
    }
    System_Ext(otel, "OTel collector", "Traces and metrics")
    Rel(client, gw, "HTTP(S), Bearer JWT")
    Rel(gw, api, "HTTP, forwards Bearer + traceparent + correlationId")
    Rel(gw, svc, "HTTP after a config-only route switch")
    Rel(gw, api, "HTTP, OIDC discovery/JWKS (internal MetadataAddress)")
    Rel(api, stores, "Existing drivers")
    Rel(gw, otel, "OTLP gRPC")
```

## Non-functional requirements

| NFR | Target | How met |
| --- | --- | --- |
| Availability SLO | TBD — owner to confirm before ARB | Stateless; run ≥2 replicas behind the platform load balancer; `/gateway/health` for probes |
| p95 latency | TBD — owner to confirm before ARB; measure the added hop against the direct-to-monolith baseline | In-process YARP, pooled HTTP connections |
| RPO / RTO | N/A — no state | Configuration is the only state and lives in source control / environment |
| Peak load | TBD — owner to confirm before ARB | Default limit 100 requests / 10 s per `sub` or client IP (`Gateway:RateLimiting`) |
| Scaling model | Horizontal | Rate-limit counters are per replica; a distributed limiter is a follow-up if exact global limits are needed |
| Data retention | N/A | Gateway stores nothing; request logs follow the existing log pipeline retention |

## Security & compliance

- **Data classification:** No data stored. Proxies requests that carry credentials (`/connect/token` form posts) and PII in module payloads; neither is logged (log line has method, path, status, route, correlation and trace ids only, no query string or body).
- **Encryption at rest:** N/A — stateless.
- **Encryption in transit:** Local compose and Aspire use HTTP on the gateway; production TLS termination at the gateway or platform load balancer is TBD before ARB. Gateway→backend traffic stays on the private network.
- **AuthN / AuthZ:** JWT bearer via `BuildingBlocks.Jwt` (issuer, audience, lifetime, signing key, `ApiScope` scope claim). Module routes require `ApiScope`; `/connect/*`, `/.well-known/*` and the root fallback are anonymous as they are on the monolith. Backends still validate the token. Each topology uses one issuer (`AuthOptions:IssuerUri` on the token issuer, `Jwt:Authority` on validators): the gateway URL in Docker Compose and `http://localhost:5100` through the gateway in split Aspire mode. The standalone monolith and Aspire's opt-in monolith mode (`Topology__UseMonolith=true`) retain `https://localhost:3000`. `Jwt:MetadataAddress` lets hosts fetch discovery/JWKS over the internal network.
- **Secrets:** None added. Signing key material (`tempkey.jwk`, DataProtection keys) stays with Identity hosts and is never mounted into the gateway.
- **Audit logging:** One structured log per request with `correlationId` and `traceId`, plus OTel traces.
- **Data residency / regions:** Unchanged.
- **Policy sections satisfied:** No cloud infrastructure (no `policy/approved-infra.yaml` in repo); no new vendor (YARP already referenced).
- **Threats considered:** unauthenticated access to module APIs (rejected at edge, 401/403 before proxying); request floods (per-client limiter, 429 + `Retry-After`); header spoofing of `correlationId` (non-GUID values replaced); exposing internal gRPC (not routed); CORS misconfiguration (explicit origin allow-list, empty by default outside Development).

## Cost

| Item | Assumption | Monthly estimate |
| --- | --- | --- |
| Gateway containers | 2 small replicas on existing cluster capacity | TBD — owner to confirm before ARB |
| **Total** | | TBD (no new managed service) |

## Operations

- **On-call rotation:** TBD — owner to confirm before ARB.
- **Runbook:** TBD; route switch and rollback steps are the config edits described in Decision.
- **Dashboards / alarms:** OTel traces/metrics (`booking_gateway`), Prometheus `/metrics`, per-request logs with route/cluster/destination. Alarm on 5xx rate, 429 rate and p95 latency (thresholds TBD).
- **Rollback plan:** Point clients back at the monolith URL, or revert the route's `ClusterId` to `monolith` (live reload for file config; recreate the gateway container when the override is an environment variable).
- **Migration / cut-over plan:** Clients move from `:3000/:3001` to the gateway URL. Per module, follow the ADR 0001/0003 readiness steps, then change only that module's route `ClusterId`.

## Policy exceptions requested

| Rule | Resource | Justification | Compensating control | Expiry |
| --- | --- | --- | --- | --- |
| none | | | | |

## Consequences

- Positive: one stable public endpoint and issuer; per-module routing switches are configuration-only and reversible; auth, CORS, rate limiting and request logging are applied in one place.
- Negative / risks: an extra network hop and a component that must be highly available; rate limits are per replica; the issuer URL must be kept consistent between gateway and Identity hosts.
- Follow-ups: production TLS and hosting; distributed rate limiting if required; service-to-service gRPC authentication (ARB follow-up from ADR 0002).

## Open questions

- Owning team, SLOs, peak load, cost and alarm thresholds.
- Where TLS terminates in production and whether the monolith ports stay externally reachable after clients move.
