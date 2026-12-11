# Architecture decision records

These records define the target architecture and implementation decisions for the AB-488 migration. The [target architecture diagram](../architecture/target-architecture.md) shows the intended end state and the route to it.

| ADR | Decision | Status |
| --- | --- | --- |
| [0001](0001-service-boundaries-and-strangler-migration.md) | Service boundaries and strangler-fig migration | Proposed |
| [0002](0002-inter-service-communication.md) | Synchronous gRPC and asynchronous RabbitMQ | Proposed |
| [0003](0003-data-ownership-and-cutover.md) | Private storage and single ownership during cutover | Proposed |
| [0004](0004-contract-versioning-and-compatibility.md) | Contract and protobuf compatibility | Proposed |
| [0010](0010-yarp-api-gateway-single-ingress.md) | YARP API gateway as the single public ingress (AB-489) | Proposed |
| [0011](0011-independent-service-artifact-pipelines.md) | Independent service and shared package publishing (AB-490) | Proposed |
| [0012](0012-standalone-kubernetes-deployment.md) | Deploy the standalone services on Kubernetes (AB-491) | Proposed |
| [0013](0013-per-service-database-and-outbox-isolation.md) | Per-service database, outbox/inbox, and MongoDB read-store isolation (AB-492) | Proposed |
| [0014](0014-standalone-identity-host.md) | Standalone Identity service host (AB-493) | Proposed |
| [0015](0015-shared-grpc-contracts-and-discovery.md) | Shared gRPC contracts, service discovery and readiness | Proposed |
| [0016](0016-per-service-observability.md) | Shared telemetry and probe contracts | Proposed |
| [0017](0017-standalone-booking-host.md) | Standalone Booking host and isolated stores | Proposed |
| [0018](0018-aspire-local-service-topology.md) | Aspire local service topology (AB-497) | Proposed |
| [0019](0019-standalone-passenger-service.md) | Standalone Passenger host | Proposed |
| [0020](0020-focused-building-blocks-packages.md) | Focused BuildingBlocks packages | Proposed |
| [0021](0021-rabbitmq-transport-for-integration-events.md) | RabbitMQ transport, per-module endpoints and inbox (AB-501) | Proposed |
| [0022](0022-standalone-flight-host.md) | Standalone Flight host | Proposed |
| [0023](0023-local-multi-service-compose.md) | Standalone services in local Docker Compose | Proposed |
| [0025](0025-cutover-rollback-and-monolith-decommission.md) | Strangler-fig cutover order, rollback, and monolith decommission (AB-505) | Proposed |
| [0026](0026-versioned-integration-event-package.md) | Versioned integration-event NuGet package | Proposed |
| [0027](0027-microservices-migration-scaffolding.md) | AB-488 microservices migration scaffolding | Proposed |

ARB ticket: **TO BE CREATED**. The final epic PR to main waits for ARB sign-off; foundation work may proceed on the integration branch.
