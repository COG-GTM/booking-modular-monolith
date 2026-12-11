# 0023 — Run the extracted services together in local Compose

- **Status:** Proposed
- **Date:** 2026-12-10
- **Jira:** AB-503 (epic AB-488)
- **ARB ticket:** TO BE CREATED
- **Owning team:** Booking system maintainers; production ownership TBD
- **Related ADRs:** [0001](0001-service-boundaries-and-strangler-migration.md), [0003](0003-data-ownership-and-cutover.md), [0010](0010-yarp-api-gateway-single-ingress.md), [0013](0013-per-service-database-and-outbox-isolation.md), [0015](0015-shared-grpc-contracts-and-discovery.md)

## Context

The four extracted hosts already have independent images and stores, but their existing Compose
paths exercise one host at a time alongside the monolith. That does not exercise the complete
service topology that the epic proposes. **T6** applies because the new topology moves JWT
discovery to standalone Identity and makes Booking's Flight and Passenger gRPC traffic cross
container boundaries. This change introduces no new host, external contract or cloud resource.

## Decision

We will add a local services overlay to the existing infrastructure Compose file. The overlay
starts YARP plus the four standalone hosts and does not run the monolith. YARP routes each
module prefix to its host; clients use the gateway origin as the token issuer, while the
gateway and hosts fetch metadata from Identity on the Compose network. Booking uses its
dedicated EventStoreDB and the hosts use their existing module-owned PostgreSQL/Mongo databases.
Each module enables background processing in its standalone host only. The monolith Compose
and the incremental Booking overlay remain available and unchanged.

## Alternatives considered

| Alternative | Why rejected |
| --- | --- |
| Do nothing and continue using the individual opt-in hosts | Does not verify that authentication, routing, messaging and gRPC work between all standalone processes. |
| Replace the monolith Compose entry point | Removes the baseline used for incremental extraction, local monolith development and rollback comparison. |
| Duplicate the infrastructure Compose file | Risks divergence of health, storage and telemetry configuration between local topologies. |

## Architecture

```mermaid
flowchart LR
  Client -->|HTTP OIDC and bearer JWT| Gateway[YARP]
  Gateway -->|HTTP OIDC and bearer JWT| Identity
  Gateway -->|HTTP bearer JWT| Flight
  Gateway -->|HTTP bearer JWT| Passenger
  Gateway -->|HTTP bearer JWT| Booking
  Flight & Passenger & Booking -->|Internal HTTP OIDC discovery and JWKS| Identity
  Booking -->|Internal h2c, no service auth| Flight & Passenger
  Identity & Flight & Passenger & Booking -->|PostgreSQL, per-service users and databases| PG[(PostgreSQL)]
  Flight & Passenger & Booking -->|Mongo wire protocol, dedicated databases| Mongo[(MongoDB)]
  Booking -->|EventStoreDB gRPC, isolated local instance| ESDB[(EventStoreDB)]
  Identity & Flight & Passenger & Booking <-->|AMQP, local credentials| Rabbit[(RabbitMQ)]
  Gateway & Identity & Flight & Passenger & Booking -->|OTLP gRPC, local network| Obs[Existing observability stack]
```

Redis and the observability backends belong to the existing local infrastructure; this
overlay does not add a new Redis dependency for the hosts.

## Non-functional requirements

- Availability and latency: local smoke verification only; production SLO and latency
  targets are TBD with the owning team. Compose waits for infrastructure and host readiness.
- RPO/RTO: no local SLA; production recovery targets and backups are TBD. Local named
  volumes carry state across container recreation, not across volume deletion.
- Load and scaling: one developer stack and one replica per host while background
  processing is enabled. The outbox does not lock rows and Booking has a single-consumer
  EventStoreDB subscription. Production peak load is TBD.

## Security and compliance

The gateway and module HTTP endpoints validate bearer JWTs except for anonymous OIDC
endpoints. Application host ports bind to loopback, and unauthenticated service-to-service
gRPC has no published port. The existing infrastructure file uses dev credentials, local
volumes and non-TLS endpoints; deploy this only on a trusted development machine and use
synthetic account and travel data. Do not commit signing keys. Identity persists the
development signing key and Data Protection keys in its named volume. Host/collector logs
aid local diagnosis but are not a production audit trail. Production encryption, key custody,
gRPC service authentication, residency, PII handling and audit retention remain ARB follow-ups.

## Cost

No incremental recurring cloud spend: the overlay runs on the developer's existing machine
and does not provision cloud infrastructure. Production sizing and cost are out of scope.

## Operations

Booking maintainers own the local Compose files, the [run instructions](../../README.md#standalone-services)
and the smoke script. Check Compose health, application logs and the existing Grafana/trace
backends when diagnosing failures. To roll back locally, stop the standalone project and start
the unchanged monolith Compose project. Data is not copied back or shared between deployments.
Production on-call, dashboards and alerts are TBD.

## Policy exceptions requested

None. This local-only change is not a request to deploy development settings or expose
unauthenticated gRPC in production.

## Open questions

The production owners must confirm service authentication, data and key cutover, service-level
targets, peak load, backup/restore and production audit requirements before merge to main.
