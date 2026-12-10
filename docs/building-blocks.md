# Shared BuildingBlocks packages

Each project under [`src/BuildingBlocks`](../src/BuildingBlocks) targets .NET 10 and produces its own
`BuildingBlocks.<name>` NuGet package. Reference just the pieces the service uses. The root
`BuildingBlocks.csproj` is a non-packable compatibility project for monolith code still migrating to
focused references; it does not include test tooling.

| Package suffix | Purpose | Direct shared project dependencies |
| --- | --- | --- |
| Core | CQRS, event contracts and dispatch, aggregate bases, paging | — |
| Contracts | Compatibility reference; event DTOs live in `Booking.Contracts.Messages` | Core |
| EFCore | Relational contexts, seeding and PostgreSQL integration | Core, Web |
| Mongo | MongoDB contexts and repositories | Core, Web |
| EventStoreDB | Streams, projections, subscriptions and checkpoints | Core, Exception, Web |
| MassTransit | In-memory/RabbitMQ transport and consumer registration | Exception, Web |
| PersistMessageProcessor | PostgreSQL outbox/inbox, delivery adapter, outbox-aware EF behavior and consume filter | EFCore, MassTransit, Polly |
| Jwt | JWT bearer setup, shared policy names and token forwarding | Web |
| Web | ASP.NET Core endpoint, versioning, configuration and HTTP event header helpers | Core |
| Validation | FluentValidation and MediatR validation | Core, Exception |
| ProblemDetails | HTTP error responses; host can supply infrastructure-specific status mappings | Exception |
| HealthCheck | Liveness, UI and checks for configured dependency endpoints | Web |
| OpenTelemetryCollector | Traces, metrics and log exporters | Core, Web |
| TestBase | Test host, Testcontainers and database fixtures | Jwt, Mongo, PersistMessageProcessor |
| Exception | Shared exceptions and gRPC error interceptor | — |
| Caching | MediatR caching behaviors | Core |
| Logging | MediatR logging behavior | Core |
| Mapster | Mapster registration | — |
| OpenApi | ASP.NET OpenAPI, Swagger UI and Scalar | — |
| Polly | Resilience policies | — |

`BuildingBlocks.HealthCheck` brings in the MongoDB, PostgreSQL, EventStoreDB, and RabbitMQ health-check providers, plus EF Core through the HealthChecks UI in-memory storage package, even when the dashboard is disabled.

For a standalone host using Swagger UI, reference both `BuildingBlocks.OpenApi` and
`BuildingBlocks.Web`. Before `builder.Build()`, call `builder.Services.AddAspnetOpenApi()` and
`builder.Services.AddCustomVersioning()` (from `BuildingBlocks.Web`) to register the versioned API
explorer. Then call `app.UseAspnetOpenApi()`. The OpenApi package brings in the API explorer library
but does not register the version explorer or depend on `BuildingBlocks.Web`.

[`Booking.csproj`](../src/Modules/Booking/src/Booking.csproj) is an example that builds with Mongo
and EventStoreDB but without EF Core, the SQL-backed outbox, or TestBase. `Core` uses MediatR,
MassTransit abstractions (for existing message IDs and topology metadata), Google.Protobuf and Sieve;
it does not depend on RabbitMQ, ASP.NET Core, or a database.

## Composing event dispatch

Use `AddModuleEventDispatcher<TModule, TEventMapper>()` to bind a scoped mapper to a module.
`AddPersistMessageProcessor<TModule>()` provides the module's PostgreSQL `IEventDelivery<TModule>`
in the monolith; other hosts can register their own scoped delivery adapter without referencing the
processor. For untyped dispatch, `AddEventDispatching()` can use a collection of scoped
`IEventMapper` implementations and an `IEventDelivery`. Unmapped events need no delivery
registration, but publishing or scheduling a mapped message without one throws.

For HTTP dispatch, `AddHttpEventDispatching()` adds correlation and user headers. Standalone hosts
must also call `app.UseCorrelationId()` after building the app and before mapping endpoints that
dispatch events. This middleware stores the incoming `correlationId` header (or generates one if
it is missing) in request state. Without it, each lookup generates a new ID instead of reusing
the request's correlation ID.

```csharp
using BuildingBlocks.Web;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHttpEventDispatching();

var app = builder.Build();
app.UseCorrelationId();
```

## Pack and use a local feed

From the repository root:

```sh
bash scripts/pack-building-blocks.sh
# Optional: build all packages at a different SemVer.
bash scripts/pack-building-blocks.sh 1.0.0-preview.2
```

The default version is `1.0.0-preview.1`. All packages from one run use the same version; a change
intended for reuse should get a fresh version so NuGet does not serve an older cached package.
Add package references in the consuming project:

```xml
<PackageReference Include="BuildingBlocks.Core" Version="1.0.0-preview.1" />
<PackageReference Include="BuildingBlocks.Mongo" Version="1.0.0-preview.1" />
```

Save this as `NuGet.Config` next to the consuming project, replacing the local source paths with
absolute paths. The exact contract package mapping keeps `Booking.Contracts.Messages` on the trusted
feed, even though the public feed has a wildcard mapping.

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="building-blocks-local" value="/absolute/path/to/booking-modular-monolith/artifacts/packages" />
    <add key="booking-local" value="/absolute/path/to/booking-modular-monolith/nuget-feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="building-blocks-local">
      <package pattern="BuildingBlocks.*" />
    </packageSource>
    <packageSource key="booking-local">
      <package pattern="Booking.Contracts.Messages" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
```

```sh
dotnet restore path/to/Service.csproj --configfile path/to/NuGet.Config --packages path/to/.nuget/packages
dotnet build path/to/Service.csproj --no-restore
```

NuGet does not check source mappings for packages already in its global cache. Start with an empty,
isolated packages directory for the standalone consumer using `--packages` as above or
`NUGET_PACKAGES`, so restore applies the configured mappings.
