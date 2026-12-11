# Standalone Booking on Kubernetes

The chart deploys one YARP gateway and four standalone hosts, not the monolith. It defaults
to local PostgreSQL, RabbitMQ, MongoDB, and EventStoreDB with persistent volumes. It does not
require Redis or an OTLP collector. Use synthetic data only. This is not a production
deployment or a live cutover recipe.

## Run on kind

Run from the repository root. Install Docker, kind, kubectl, Helm 3, OpenSSL, curl and jq.
Use a cluster with a default dynamic StorageClass and enough memory for the four hosts and
four backing services (8 GiB available to Kubernetes is a reasonable start).

```bash
kind create cluster --name booking
context=kind-booking

docker build -f src/Gateway/Dockerfile -t booking-gateway:local .
docker build -f src/Modules/Identity/Dockerfile -t booking-identity:local .
docker build -f src/Modules/Flight/Dockerfile -t booking-flight:local .
docker build -f src/Modules/Passenger/Host/Dockerfile -t booking-passenger:local .
docker build -f src/Modules/Booking/Host/Dockerfile -t booking-booking:local .
kind load docker-image --name booking booking-gateway:local booking-identity:local \
  booking-flight:local booking-passenger:local booking-booking:local

helm repo add traefik https://traefik.github.io/charts
helm upgrade --install booking-ingress traefik/traefik --version 43.2.0 \
  --kube-context "$context" -n traefik --create-namespace \
  --set service.spec.type=ClusterIP --set providers.kubernetesCRD.enabled=false \
  --set ingressClass.name=traefik --set image.registry=mirror.gcr.io \
  --set image.repository=library/traefik --wait

bash deployments/helm/create-local-secrets.sh "$context"
helm upgrade --install booking deployments/helm/booking --kube-context "$context" \
  -n booking-services --set identity.seedDemoUsers=true \
  --set publicOrigin=http://localhost:15100 --wait --timeout 7m
kubectl --context "$context" -n booking-services get deploy,statefulset,pods,svc,ingress,pvc
```

For minikube, start with `minikube start --memory=8192`, use `context=minikube`, and use
`minikube image load IMAGE` for each of the five images instead of `kind load`.
The chart has fixed DNS names, so install one release per namespace. If using a
different Ingress controller, set `ingress.className` to its IngressClass name.

### Verify ingress, DNS and a booking

Run these two port-forwards in separate terminals (use your cluster's context).
The first exposes the Ingress controller, not the gateway Service, so requests exercise
the Ingress routing rule. EventStoreDB is forwarded to loopback only for the final smoke assertion.

```bash
kubectl --context kind-booking -n traefik port-forward svc/booking-ingress-traefik 15100:80
kubectl --context kind-booking -n booking-services port-forward svc/eventstore 12113:2113
```

```bash
kubectl --context kind-booking -n booking-services exec deploy/gateway -- \
  getent hosts identity-service flight-service passenger-service booking-host
curl --fail http://localhost:15100/gateway/health
BOOKING_SMOKE_KUBE_CONTEXT=kind-booking BOOKING_SMOKE_GATEWAY_URL=http://localhost:15100 \
  bash scripts/smoke-compose-booking.sh
```

The Kubernetes smoke test requires an explicit ingress origin matching `publicOrigin`. The
example uses port 15100 to avoid the standalone Compose gateway on port 5100. It checks OIDC
discovery and token issuance, Passenger registration over RabbitMQ,
Flight access, Booking creation over internal Flight and Passenger gRPC, the Mongo projection
and the EventStoreDB event. It requires demo seeding and consumes a seat on the seeded flight.
Do not run this against a shared or production deployment.

## Configuration and operations

- The module pods use `/health/ready` for dependency readiness and all application pods use
  `/health/live` for startup and liveness. The gateway pod checks `/gateway/health` so a Booking
  outage does not remove access to the other modules; gateway clients can check Booking readiness
  separately at `/health/ready`.
- The chart does not install the observability stack. To send traces, metrics and logs to an
  existing collector, set `ObservabilityOptions__UseOTLPExporter: "true"` and
  `ObservabilityOptions__OTLPOptions__OTLPGrpcExporterEndpoint` to its reachable gRPC URL in
  each application's `services.<name>.env`. Scrape each application's internal HTTP `/metrics`
  using the [dashboard job names and source label](../configs/dashboards.md#booking-services);
  the gateway's in-cluster Service name is `gateway`.
- The gateway is the only Ingress backend. REST and OIDC use ClusterIP Services;
  `flight-service:5203` and `passenger-service:5201` are internal h2c gRPC. Gateway
  and host JWT validators fetch metadata via `identity-service:8080` but validate the public
  issuer. Set `publicOrigin` to the exact client-facing origin and `ingress.host` to its DNS
  name. `ingress.tlsSecret` references a precreated TLS Secret. With an HTTPS controller
  or additional proxy, verify discovery returns the public HTTPS URLs, configure trusted
  forwarding for that topology, and verify token issuance and validation before exposing it.
- Requests, limits and optional CPU HPAs are configurable in [values.yaml](booking/values.yaml).
  When overriding a service's resource request, also set the matching limit to at least that
  request. Other resource defaults remain in place.
  HPA needs a metrics API (e.g. Metrics Server). The chart enforces one replica and a
  non-overlapping `Recreate` rollout while a module's background processing is on; its outbox
  has no row locking and Booking's EventStoreDB subscription is single-consumer. Do not switch on
  the same workers in both a standalone host and the monolith. Before disabling
  `backgroundProcessingEnabled` to scale a host, assign exactly one other owner for that
  module's background work. Without an owner, outbox delivery, consumers and projections stall.
  The monolith can remain the owner while it owns the module's traffic and state; once using
  standalone databases, a separate worker deployment must use the same module stores and broker
  as the scaled hosts. Identity also requires a precreated ReadWriteMany claim with the shared
  Data Protection and Duende automatic signing keys, a shared signing-key Secret, and demo
  seeding off. Initialize databases and read models with one replica before scaling.
- The local bootstrap creates unique passwords outside Helm values and does not rotate them.
  PostgreSQL initializes `identity_service`, `flight_service`, `passenger_service`, and
  `booking_host_outbox` with distinct owners on first use. Never pair the script with preexisting
  data and missing Secrets; restore the matching Secrets or start a fresh local cluster.
- Identity persists the generated local `tempkey.jwk`, Data Protection ring, and Duende's
  automatic signing keys on the `identity-keys` PVC. To preserve an existing issuer's tokens,
  supply its protected Duende `tempkey.jwk` via a Secret and set `identity.signingKeySecret`.
  The file mounts read-only. If the original issuer also uses automatic signing keys, provision
  those in `AutomaticSigningKeys/` and their Data Protection ring in `DataProtection-Keys/`
  on the `identity.existingKeysClaim`. For existing cookies, also match the application discriminator (set
  `identity.dataProtectionApplicationName` if needed). Restart the Identity Deployment after
  replacing a signing-key Secret, since subPath mounts are not refreshed on running pods.
- Use `kubectl -n booking-services describe pod …` and `kubectl -n booking-services logs …`
  to troubleshoot. Storage persists across pod recreation; uninstalling the release can remove
  its chart-managed Identity claim. Back up required keys and data first, or supply an existing
  Identity claim. This single-node environment has no availability or backup guarantees.

## Supply external dependencies

Set `local.enabled=false`, provide registry-qualified app images, and supply existing runtime
Secrets in the release namespace before installing. Set each module's `services.<name>.existingSecret`
to its Secret name (default names below) and provide `identity.signingKeySecret` separately.
Each module Secret is loaded as environment variables. Keep credentials and signing keys out of
values files. Changes to Secret-backed environment variables require a pod restart.

| Secret | Required keys |
| --- | --- |
| `booking-identity-runtime` | `PostgresOptions__ConnectionStrings__Identity`; `RabbitMqOptions__HostName`, `RabbitMqOptions__UserName`, `RabbitMqOptions__Password` (or `ConnectionStrings__rabbitmq`) |
| `booking-flight-runtime` | `PostgresOptions__ConnectionStrings__Flight`, `MongoOptions__ConnectionString`, `ConnectionStrings__rabbitmq` |
| `booking-passenger-runtime` | `PostgresOptions__ConnectionStrings__Passenger`, `MongoOptions__ConnectionString`; `RabbitMqOptions__HostName`, `RabbitMqOptions__UserName`, `RabbitMqOptions__Password` (or `ConnectionStrings__rabbitmq`) |
| `booking-booking-runtime` | `ConnectionStrings__booking-persist-message`, `ConnectionStrings__mongo`, `ConnectionStrings__rabbitmq`, `EventStoreOptions__ConnectionString` |
| Identity signing-key Secret | `tempkey.jwk` (the existing Duende signing-key file, not the repository sample key) |

For Booking, use a direct-node EventStoreDB URI (`esdb://<node-host>:2113`) or a discovery
URI (`esdb+discover://`) with reachable gossip seeds. Readiness probes `/health/live` on
the configured node or gossip seeds and passes if the node or at least one seed responds
successfully.

Provision isolated databases and appropriate permissions for each host. Local insecure backing
services, developer authentication defaults and unauthenticated inter-service gRPC are not
production security controls. Pilot and production requirements are tracked in
[ADR 0012](../../docs/adr/0012-standalone-kubernetes-deployment.md).
