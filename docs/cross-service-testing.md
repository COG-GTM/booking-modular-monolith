# Cross-service test harness

Run the contract checks and the booking scenario from the repository root:

```sh
dotnet test src/Contracts/Contract.Test/Contract.Test.csproj
bash scripts/run-cross-service-e2e.sh
```

The second command needs Docker with Compose v2, Bash, and Python 3. It builds the actual Gateway and four service images, creates a fresh project and data volumes, waits for readiness, and tears down that project's containers and volumes on exit. The monolith is not started; each host runs one instance with its background processing enabled. Only the gateway is published, on loopback at port 5510. Use `E2E_GATEWAY_PORT` if that port is busy. Set `E2E_POSTGRES_IMAGE`, `E2E_MONGO_IMAGE`, `E2E_RABBITMQ_IMAGE`, or `E2E_EVENTSTORE_IMAGE` to override the test images; otherwise the script falls back to Google's Docker Hub mirror if a Docker Hub pull fails.

The scenario gets real Identity tokens through the gateway, registers a unique user, and verifies the resulting Passenger projection and REST response. It then books the seeded Flight using that Passenger, verifies the persisted Booking projection, and checks that Flight no longer offers the reserved seat. The isolated Booking integration test additionally correlates its stored outbox row to the broker delivery of `BookingCreated`.

When exercising the flow with a newly created flight or passenger, wait for the corresponding GET endpoints to return the projected records before posting the booking. Also wait for `GET /api/v1/flight/get-available-seats/{flightId}` to return at least one seat in `seatDtos`: Booking calls the same availability query over gRPC, and the query fails if no available seats are projected. Create operations can return before these projections are ready. The booking response's numeric `id` is the EventStoreDB stream revision (normally `0` for a new booking), not the booking GUID; the harness verifies the booking using its unique description and projected record.

The contract baselines record published v1 members, not expected snapshots of every current member. A compatible addition can be deployed without changing a baseline; add its entries once it becomes a supported contract. Do not replace or remove a published entry to make CI green: version an incompatible message or RPC side by side instead. Shape checks do not replace semantic and rollout compatibility review. The message test inspects the same pinned package the services consume; the package verification job separately checks that the artifact matches source.

This Compose file is for development and CI only. It uses demo credentials and is not a deployment or cutover configuration.
