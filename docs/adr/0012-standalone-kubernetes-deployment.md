# 0012 — Deploy the standalone services on Kubernetes

- **Status:** Proposed
- **Date:** 2026-12-10
- **Jira:** AB-491 (epic AB-488)
- **ARB ticket:** TO BE CREATED
- **Owning team:** Booking system maintainers; production ownership TBD
- **Related ADRs:** [0003](0003-data-ownership-and-cutover.md), [0010](0010-yarp-api-gateway-single-ingress.md), [0013](0013-per-service-database-and-outbox-isolation.md), [0015](0015-shared-grpc-contracts-and-discovery.md), [0023](0023-local-multi-service-compose.md)

## Context

Compose validates the extracted hosts on a single Docker network but cannot exercise Kubernetes
service discovery, readiness routing, storage, or rollout behavior. **T6** applies: this chart
adds a cluster Ingress boundary in front of YARP and exposes unauthenticated Flight and Passenger
gRPC only within the cluster. **T3** applies to the optional local Traefik controller; the chart
accepts an existing IngressClass. There is no new data-store technology or managed cloud resource.

## Decision

We will ship a Helm chart that deploys YARP and the four standalone hosts to a single namespace.
Only YARP receives Ingress traffic. The chart uses ClusterIP DNS for internal REST, OIDC metadata
and h2c gRPC. Developers can deploy persistent, single-node backing services in the cluster;
operators can disable these and supply isolated external databases and credentials via existing
Secrets. The monolith deployment is unchanged.

## Alternatives considered

| Alternative | Why rejected |
| --- | --- |
| Do nothing and use only Compose | Does not validate cluster discovery, Ingress, or Kubernetes rollout semantics. |
| Maintain static manifests per environment | Repeats the topology and makes the one-worker rollout constraint easier to miss. |
| Expose each service with its own Ingress | Breaks the single public entry point and needlessly exposes internal endpoints. |

## Architecture

```mermaid
flowchart LR
  Client -->|HTTP locally; OIDC or bearer JWT| Ingress[Cluster Ingress / Traefik locally]
  Ingress -->|HTTP; forwards client credentials| Gateway[YARP]
  Gateway -->|HTTP; OIDC or verified bearer JWT| Identity
  Gateway -->|HTTP; bearer JWT| Flight & Passenger & Booking
  Gateway & Flight & Passenger & Booking -->|Internal HTTP discovery and JWKS; anonymous| Identity
  Booking -->|Internal h2c gRPC; no service auth| Flight & Passenger
  Identity & Flight & Passenger & Booking -->|PostgreSQL; distinct database roles| PG[(PostgreSQL)]
  Flight & Passenger & Booking -->|Mongo protocol; local unauthenticated| Mongo[(MongoDB)]
  Booking -->|ESDB gRPC; local insecure| ESDB[(EventStoreDB)]
  Identity & Flight & Passenger & Booking <-->|AMQP; credentials in Secrets| Rabbit[(RabbitMQ)]
  Identity -->|Read-only file; writable automatic signing and Data Protection keys| Keys[(Signing key Secret / key storage PVC)]
```

## Non-functional requirements

The local cluster has no availability, latency, RPO or RTO guarantees. Kubernetes probes check
host readiness and restart unhealthy processes. Single-node storage survives pod replacement
but does not provide backups. Keep one replica with non-overlapping replacement while a host
owns background work. CPU autoscaling is available with background work off and (for Identity)
shared signing and Data Protection keys. Expected peak load, production SLOs and recovery targets
are TBD with the owning team.

## Security and compliance

Only synthetic data is allowed in local clusters. Ingress routes to YARP; protected module APIs
use bearer JWTs. Unauthenticated gRPC uses ClusterIP, which limits exposure but is not a security
boundary against other cluster workloads. Credentials are supplied as Kubernetes Secrets; signing
keys may be mounted read-only. Local HTTP, insecure backing services, unauthenticated gRPC and
the existing demo Identity client are not production-approved settings. Production requires
trusted TLS/forwarding, encryption at rest and in transit, key custody and rotation, network
isolation and service authentication review, and review of PII classification, audit retention
and residency. Kubernetes application logs are for diagnosis, not a production audit trail.

## Cost

No recurring cloud spend for the local topology; it runs on the developer machine and provisions
no managed cloud resources. Production cluster, storage and external dependency sizing and cost are
TBD with the owning team.

## Operations

Booking maintainers own the [cluster runbook](../../deployments/helm/README.md), chart and smoke
test. For local incidents, inspect Ingress routing, Kubernetes events and service logs.
Production on-call, dashboards, alarms and recovery procedures are TBD. Roll back the chart
release to a previous revision without moving data. The monolith remains separately deployable;
do not start its background workers against live service state or treat rollback as a data cutover.

## Policy exceptions requested

None. Local scaffolding does not authorize a production cluster, public insecure endpoints or
use of unauthenticated production gRPC.

## Open questions

Confirm the production cluster/Ingress ownership, access model, TLS and service-auth strategy,
data/key migration, SLOs, peak load, cost, backups and audit requirements before merging to main.
