# 0016 — Use shared telemetry and probe contracts for booking services

- **Status:** Proposed
- **Date:** 2026-12-10
- **Jira:** AB-495 (epic AB-488)
- **ARB ticket:** TO BE CREATED
- **Owning team:** Booking system maintainers; production telemetry owner TBD
- **Triage:** ARB_LIGHT — operational rollout of existing telemetry infrastructure to the standalone services

## Context

Splitting the monolith introduces process and broker boundaries. Without a stable service identity or a preserved trace parent, operators cannot follow a booking or locate a failing dependency. Orchestration needs to distinguish a running process from an instance that can serve traffic. There is no new deployable workload, collector, data store, business dependency, or authorization boundary in this change.

## Decision

We will use the same ServiceDefaults in the gateway, monolith and all four service hosts. We will use W3C context across HTTP and gRPC and restore the originating context from the persisted outbox before MassTransit publishes. We will export to the existing collector, expose process-specific metrics for Prometheus, and index Loki logs by service name with trace/span IDs as structured metadata. Each host exposes distinct HTTP liveness and readiness paths; Compose probes readiness without changing which host owns business traffic.

## Alternatives considered

| Alternative | Why rejected |
| --- | --- |
| Leave each service's diagnostics as-is | Makes a single booking difficult to follow and leaves orchestration with inconsistent probes. |
| Use gateway correlation IDs alone | They are not causal span parents and do not survive the asynchronous outbox correctly. |
| Deploy a monitoring stack per service | Adds operational cost and makes cross-service correlation harder. |

## Architecture

```mermaid
C4Container
    title Booking telemetry and trace context
    Container(gateway, "Gateway", "YARP", "W3C proxy and OTel")
    Container(booking, "Booking Host", ".NET", "REST, gRPC clients and OTel")
    Container(flight, "Flight Host", ".NET", "gRPC and OTel")
    Container(passenger, "Passenger Host", ".NET", "gRPC and OTel")
    Container(other, "Monolith and Identity Host", ".NET", "HTTP and OTel")
    ContainerQueue(broker, "RabbitMQ", "AMQP", "Existing integration events")
    Container(otel, "Collector", "OTLP", "Existing telemetry ingress")
    Container(backends, "Tempo, Jaeger and Loki", "OTLP", "Existing traces and log storage")
    Container(prom, "Prometheus", "HTTP", "Existing pull metrics")
    Container(grafana, "Grafana", "HTTP", "Provisioned service dashboards")
    Rel(gateway, booking, "HTTP, existing JWT + traceparent")
    Rel(booking, flight, "Private HTTP/2 gRPC, existing unauthenticated transport + traceparent")
    Rel(booking, passenger, "Private HTTP/2 gRPC, existing unauthenticated transport + traceparent")
    Rel(other, broker, "AMQP with existing broker credentials and trace context")
    Rel(broker, passenger, "AMQP with existing broker credentials and trace context")
    Rel(gateway, otel, "Private OTLP gRPC, no auth in local Compose")
    Rel(booking, otel, "Private OTLP gRPC, no auth in local Compose")
    Rel(flight, otel, "Private OTLP gRPC, no auth in local Compose")
    Rel(passenger, otel, "Private OTLP gRPC, no auth in local Compose")
    Rel(other, otel, "Private OTLP gRPC, no auth in local Compose")
    Rel(otel, backends, "Private OTLP, no auth in local Compose")
    Rel(prom, booking, "HTTP /metrics; same scrape contract on each host")
    Rel(grafana, prom, "Private HTTP, existing Prometheus data source")
    Rel(grafana, backends, "Private HTTP, existing trace/log data sources")
```

## Non-functional requirements

- Availability SLO and p95 latency budget: TBD — owner to confirm before ARB. Telemetry export is batched and not a readiness dependency.
- RPO/RTO: TBD for production telemetry. Business data recovery and message retry contracts are unchanged.
- Peak load and scaling: TBD. Use parent-based sampling and retention sizing before production; dashboard logs index on low-cardinality service names, not trace or instance IDs.

## Security and compliance

No new auth boundary or secret is introduced. Local probes return status only and internal telemetry uses the existing cleartext development network. Do not expose the scrape endpoints or collector as production ingress. The outbox persists trace parent/state, not arbitrary baggage. Logs and traces may contain sensitive application metadata; production redaction, retention/residency, encryption, RBAC and audit policy are TBD before ARB. Existing JWT validation and broker credentials are unchanged.

## Cost

No new infrastructure line item in the local Compose stack. Incremental production collector/ingestion and retention cost is TBD — owner to estimate from sampled spans, logs, scrape cadence and retention before ARB.

## Operations

See the [observability runbook](../../deployments/configs/dashboards.md). Booking maintainers own the scaffold; production on-call, alert policies and retention are TBD. Roll back the deployment configuration to remove standalone scrape jobs or disable the hosts' OTLP exporters without moving business traffic. Older outbox rows remain replayable and the payload schema is unchanged.

## Policy exceptions requested

None for local Compose. Merge to main waits on architecture review.

## Open questions

Who owns production on-call and telemetry storage? What are the production sampling, access, retention, volume, SLO and cost limits?
