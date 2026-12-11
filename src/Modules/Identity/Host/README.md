# Standalone Identity host

Identity.Host uses only Identity's application module. It applies Identity migrations, seeds roles, and creates its typed outbox in `identity_service`. The default transport publishes `UserCreated` to RabbitMQ. Other modules and their databases are not required.

## Run locally

From the repository root:

```sh
IDENTITY_SERVICE_BACKGROUND_PROCESSING_ENABLED=true \
  docker compose -f deployments/docker-compose/docker-compose.yaml up -d --build --wait identity-service
curl -fsS http://localhost:5204/health
```

This starts the host, PostgreSQL and RabbitMQ, not the monolith. `/alive` is liveness and `/health` reports dependency readiness. Local Compose and the development launch profile opt into the module's demo users. The existing `client` password grant at `/connect/token` issues a token with scope `booking-modular-monolith`; pass it as a bearer token to `POST /api/v1/identity/register-user`. The developer signing credential, demo client/users, PostgreSQL credentials and HTTP listener are local-development settings, not production defaults to adopt.

You can also start just `postgres` and `rabbitmq` in Compose and run `dotnet run --project src/Modules/Identity/Host`. Local PostgreSQL runs its initialization SQL only on a new volume; for an existing volume, have the PostgreSQL administrator apply just the Identity service role/database/permission statements in [init-databases.sql](../../../../deployments/configs/postgres/init-databases.sql). Do not point the host at the monolith database.

## Side by side

- By default Compose leaves Identity background processing active in the monolith and disabled in the opt-in service, without changing gateway routes. To move processing, set `MONOLITH_IDENTITY_BACKGROUND_PROCESSING_ENABLED=false` and `IDENTITY_SERVICE_BACKGROUND_PROCESSING_ENABLED=true` and recreate the affected containers. Run one active replica; this does not prevent conflicting HTTP writes to separate stores, so route writes only to the intended Identity owner.
- Only the standalone service mounts the Compose `identity-keys` volume by default. For local development, uncomment the `identity-keys:/identity-keys` mount under `booking_modular_monolith` and set `MONOLITH_IDENTITY_SIGNING_KEY_PATH=/identity-keys/tempkey.jwk` to share a dev-only key. On a fresh local setup, start one issuer first to initialize the key before starting the other.
- For a deployed handoff, have the operator securely provision the same protected, non-committed signing key on both hosts and point `AuthOptions:SigningKeyPath` at it. Use the current issuer's operator-provisioned key to preserve outstanding tokens. Do not import the repository's checked-in `src/Api/src/tempkey.jwk`: it is for development only.
- The monolith also keeps its default Data Protection key location and cookie scope. To share the ring, enable the same monolith volume mount, provision the existing keys in the volume, and set `MONOLITH_IDENTITY_DATA_PROTECTION_KEYS_PATH=/identity-keys/DataProtection-Keys`. Both Compose images use the same content root, so leave `IDENTITY_DATA_PROTECTION_APPLICATION_NAME` unset to retain the existing cookie scope. If hosts use different content roots, set the same `AuthOptions:DataProtectionApplicationName` on both when configuring `AuthOptions:DataProtectionKeysPath`. To retain existing cookies, use the original application discriminator.
- For a gateway cutover, set `IDENTITY_SERVICE_ISSUER_URI` to the public gateway issuer (locally `http://localhost:5100`), and repoint the gateway Identity API, OIDC and discovery routes and internal JWT metadata address at the standalone service. Set `IDENTITY_SERVICE_SEED_DEMO_USERS=false` for a migrated store. The route switch and user migration are not done by this scaffold; see [ADR 0014](../../../../docs/adr/0014-standalone-identity-host.md).
