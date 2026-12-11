# Dashboards

## Booking services

Compose provisions six **Booking Platform** dashboards in Grafana. Open
`http://localhost:3000` with standalone infrastructure Compose or
`http://localhost:3003` with the full Compose stack (override `GRAFANA_PORT`
for the full stack if needed). Each dashboard
shows the service's direct Prometheus scrape, request rates, 5xx rate, p95
latency and Loki logs. Prometheus jobs are keyed by the Compose service
deployment; optional hosts show as down until their profile or overlay runs.
The dashboard's Prometheus panels select `metrics_source="direct"` so OTLP
remote-write copies do not contribute to the same request rates or latency.

| Host | Default `service.name` / Prometheus job | Compose HTTP target |
| --- | --- | --- |
| Gateway | `booking-gateway` | `booking_gateway:80` |
| Monolith | `booking-modular-monolith` | `booking-modular-monolith:80` |
| Booking | `booking-service` | `booking-host:8080` |
| Flight | `flight-service` | `flight-service:5202` |
| Passenger | `passenger-service` | `passenger-service:5200` |
| Identity | `booking-identity-service` | `identity-service:8080` |

Every host exports OTLP to the Compose collector at `otel-collector:4317`.
Resource identity is configurable with `OTEL_SERVICE_NAME` or
`ObservabilityOptions:ServiceName`. If you rename a host's telemetry resource,
update the dashboard's Loki selector to match. Logs are queried with
`{service_name="booking-service"}`; `trace_id` and `span_id` are structured
metadata on logs written during a span. Use the trace ID to jump to Tempo or
look up the same trace in Jaeger at `http://localhost:16686`.

To follow a booking across processes, start the Booking overlay and the
`flight`, `passenger`, and `identity` profiles. Set
`BOOKING_FLIGHT_GRPC_ADDRESS=http://flight-service:5203` and
`BOOKING_PASSENGER_GRPC_ADDRESS=http://passenger-service:5201` for the Booking
host, then send an authenticated CreateBooking through the gateway using a flight
and passenger present in the standalone stores. Look up its W3C trace ID and
check for Gateway and Booking HTTP spans and Flight/Passenger gRPC server spans.
For asynchronous events, the dispatcher restores the stored W3C trace parent;
older outbox rows still publish without a stored parent.

Use `GET /health/live` for process liveness and `GET /health/ready` for module
and monolith readiness. Helm probes the hosts' HTTP ports, not their gRPC ports.
The gateway is an exception: Helm and `docker-compose.services.yaml` check
`/gateway/health` for gateway readiness. In those deployments, the gateway forwards
`/health/ready` to Booking, so using it as a gateway probe would remove otherwise
healthy gateways from service during a Booking outage. Helm uses `/health/live`
for gateway liveness. Keep telemetry and probes on the internal network in production.

## Reference dashboards

- [Introducing ASP.NET Core metrics and Grafana dashboards in .NET 8](https://devblogs.microsoft.com/dotnet/introducing-aspnetcore-metrics-and-grafana-dashboards-in-dotnet-8/)
- [ASP.NET Core](https://grafana.com/grafana/dashboards/19924-asp-net-core/)
- [ASP.NET Core Endpoint](https://grafana.com/grafana/dashboards/19925-asp-net-core-endpoint/)
- [Node Exporter Quickstart and Dashboard](https://grafana.com/grafana/dashboards/13978-node-exporter-quickstart-and-dashboard/)
- [PostgreSQL Exporter Quickstart and Dashboard](https://grafana.com/grafana/dashboards/14114-postgres-overview/)
- [RabbitMQ-Overview](https://grafana.com/grafana/dashboards/10991-rabbitmq-overview/)