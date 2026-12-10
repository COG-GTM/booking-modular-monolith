# 0014 — Standalone Identity service host

- **Status:** Proposed
- **Date:** 2026-12-10
- **ARB ticket:** TO BE CREATED
- **Authors:** Devin (AB-493, epic AB-488)
- **Owning team:** TBD — owner to confirm before ARB
- **Related ADRs:** [0001](0001-service-boundaries-and-strangler-migration.md), [0003](0003-data-ownership-and-cutover.md), [0010](0010-yarp-api-gateway-single-ingress.md), [0013](0013-per-service-database-and-outbox-isolation.md), [0021](0021-rabbitmq-transport-for-integration-events.md), [0026](0026-versioned-integration-event-package.md)

## Context

The monolith currently owns token issuance and user registration. To move these capabilities behind the gateway without changing their contracts, Identity needs its own executable, database and publisher while the monolith remains available. ARB triggers: **T1** (new independently deployable Identity host), **T2** (new Identity database and role), **T6** (separate deployment of the OIDC issuer and shared signing/data-protection material), and **T8** (cutover affects gateway JWT discovery and any service that validates the issuer or consumes `UserCreated`).

## Decision

We will reuse the Identity module's Duende, endpoints, migrations, seeder and typed outbox in an Identity-only ASP.NET Core host. The database `identity_service` and role `identity_service_user` are distinct from the monolith's Identity store. The outbox publishes the existing `UserCreated` contract to RabbitMQ using MassTransit's unchanged topology and message identifier. The host ships with OpenTelemetry and liveness/readiness probes. The gateway keeps its existing configuration: changing the owner of a route is a separate cutover. During overlap, only the active owner runs the Identity background worker/consumers, and only one replica of that owner runs them. A stable issuer and shared keys allow tokens to validate across hosts; this does not copy users or synchronize writes.

## Alternatives considered

| Alternative | Why rejected |
| --- | --- |
| Do nothing and keep Identity in the monolith | Keeps the release and runtime coupled to every module. |
| Deploy the monolith with only Identity routes exposed | Retains other modules' runtime dependencies and initialization. |
| Point both deployments at the monolith database | Violates storage ownership and lets two hosts change the same user records. |

## Architecture

```mermaid
C4Container
    title Identity host before cutover
    Person(client, "API client")
    System_Boundary(booking, "Booking") {
        Container(gateway, "YARP gateway", "ASP.NET Core", "Monolith remains the default route target")
        Container(monolith, "Monolith API", "ASP.NET Core + Duende", "Current Identity route owner and Passenger consumer")
        Container(identity, "Identity.Host", "ASP.NET Core + Duende", "Token issuer, registration, outbox relay")
        ContainerDb(identityDb, "identity_service", "PostgreSQL", "Users, roles and Identity outbox")
        ContainerDb(monolithDb, "identity_modular_monolith", "PostgreSQL", "Unchanged monolith Identity store")
        ContainerDb(keys, "Identity key volume", "Filesystem", "Developer signing and data-protection keys")
        ContainerQueue(broker, "Integration events", "RabbitMQ", "UserCreated exchange")
        Container(otel, "Collector", "OpenTelemetry", "Existing collector")
    }
    Rel(client, gateway, "HTTPS in production; bearer on registration, OAuth client + user credentials for token")
    Rel(gateway, monolith, "HTTP, forwards bearer; OIDC discovery/JWKS")
    Rel(gateway, identity, "HTTP after cutover, forwards bearer; OIDC discovery/JWKS")
    Rel(identity, identityDb, "PostgreSQL, identity_service_user")
    Rel(monolith, monolithDb, "PostgreSQL, identity_user")
    Rel(identity, broker, "AMQP, broker credentials; publishes UserCreated")
    Rel(broker, monolith, "AMQP, broker credentials; Passenger consumes UserCreated")
    Rel(identity, keys, "Restricted filesystem mount")
    Rel(monolith, keys, "Restricted filesystem mount")
    Rel(identity, otel, "OTLP gRPC, existing private network; no app authentication in local Compose")
```

## Non-functional requirements

| NFR | Target / approach |
| --- | --- |
| Availability SLO and p95 latency | TBD — owner to confirm before ARB. Establish baselines for token and registration requests. |
| RPO/RTO | TBD — owner to confirm before ARB. Restore the Identity database and credential material; retain pending outbox records. |
| Expected peak load | TBD — owner to confirm before ARB. Measure password-grant load and outbox lag. |
| Scaling model | One active replica with background processing enabled until the relay has a concurrency-safe claim. |
| Retention | TBD — owner to confirm before ARB for the Identity store, outbox and broker. |

## Security & compliance

- **Classification:** Auth records include email, salted password hashes and passport numbers; `UserCreated` contains name and passport number. Confirm classification, residency, retention and audit requirements with the owner.
- **Authentication and authorization:** Reuse the existing Duende clients, JWT issuer/audience and registration scope policy. Local loopback Compose is development-only. Production issuer TLS, key rotation, client secrets and replacement of the demo password-grant client require review before production. The standalone host seeds demo users only when explicitly enabled (Development launch profile and local Compose enable it).
- **Encryption and secrets:** The dev volume's key files and local database/broker credentials are not a production secret store. Production must protect keys and PII at rest, require TLS for credential-bearing traffic, and supply environment-specific database/broker credentials from the platform secret store.
- **Audit logging:** Existing IdentityServer events and OpenTelemetry are reused. Protect the logs and agree on retention and redaction; do not enable request-body or Identity pipeline debug logging with live credentials.
- **Policy:** Dedicated database role with no cross-database access. No new cloud resources or vendor introduced; no policy exception requested.

## Cost

| Item | Assumption | Monthly estimate |
| --- | --- | --- |
| Local development / CI | Existing local PostgreSQL and RabbitMQ; one additional development host when requested | $0 recurring cloud spend |
| Production | One additional app replica, Identity storage, backups and telemetry using existing platforms | TBD — owner to confirm before ARB |

## Operations

- **Ownership / on-call:** TBD — owner to confirm before ARB.
- **Runbook:** [Identity host local operation](../../src/Modules/Identity/Host/README.md). Production backfill, freeze, data validation and recovery follow [ADR 0003](0003-data-ownership-and-cutover.md).
- **Monitoring:** Probe `/alive` for process liveness and `/health` for readiness. Reuse the OpenTelemetry collector; confirm token errors, database health, broker health and outbox backlog alarms before ARB.
- **Cutover and rollback:** Keep the public issuer stable and provision/import key material before starting both hosts; only one owner may create or rotate keys. Disable demo seeding for a backfill. Freeze writes, drain the old outbox, migrate and validate user data, switch the Identity background-processing flags, then repoint the Identity routes/discovery. Reverse the routing and flags only after accounting for writes accepted by the new owner; reversing configuration alone does not reconcile databases.

## Policy exceptions requested

None.

## Open questions

- Confirm Identity ownership/on-call, NFR targets, production key and secret management, broker security, capacity and cost before ARB.
- Finalize user backfill, handling of any pending or seeded events, and issuer/credential continuity checks in the cutover runbook before moving production traffic.
