# Integration-event contracts

The four Booking modules use [`Booking.Contracts.Messages`](../src/Contracts/Booking.Contracts.Messages) from the [repository-local NuGet feed](../nuget-feed). For a new producer or consumer, use an exact version range so a missing artifact fails restore rather than selecting another version:

```xml
<PackageReference Include="Booking.Contracts.Messages" Version="[1.0.0]" />
```

Repository builds restore the checked-in package using [NuGet.Config](../NuGet.Config); no package bootstrap is required. To use it outside this repository, add the trusted local feed directory as a NuGet source and configure `packageSourceMapping` so that `Booking.Contracts.Messages` can resolve only from that source, as shown in this repository's configuration.

## Compatibility

- Treat the existing unsuffixed message types, such as `UserCreated`, as V1. Keep their namespaces, names, existing fields, field types and meanings. MassTransit uses the namespace and type name in the message URN and topology; the outbox also persists the full type name.
- Evolve a published type only by adding optional fields with defaults that make sense when deserializing old messages. Existing consumers must continue to accept messages they already support and ignore unknown fields.
- For breaking payload or semantic changes, introduce a separate V-suffixed type, such as `UserCreatedV2`. Keep the earlier type and compatible producers/consumers until deployed and rollback versions no longer rely on it and outstanding messages have drained. Coordinate rollout to avoid processing one business event twice.

## Release a package version

1. Review compatibility with the affected producer and consumers. Bump `Version` in the contract project: patch for compatible fixes, minor for additive API changes (including a new event type alongside the original), major for breaking package API changes. The package version and message schema versions are independent.
2. Install the SDK pinned in the [contracts project's global.json](../src/Contracts/Booking.Contracts.Messages/global.json). From the repository root, pack into a staging directory:

   ```sh
   (cd src/Contracts/Booking.Contracts.Messages && dotnet pack -c Release -o ../../../artifacts/contracts)
   ```

3. Add the new `.nupkg` to `nuget-feed/` without replacing an existing version. In this monolith solution, update every `Booking.Contracts.Messages` reference (BuildingBlocks and all four modules) to the new version in the same commit as the source and package; the API host restores them in one NuGet graph. Only services that build as separate hosts can pin versions independently. Keep older packages available for those hosts.
4. Build and run the solution tests. When an event changes, also verify both previous/current producer and consumer combinations that can coexist, including queued events from the older producer.
5. Release a new set of BuildingBlocks packages before upgrading package-based hosts. `BuildingBlocks.Core` pins `Booking.Contracts.Messages` exactly, so previously packed BuildingBlocks still require the old contract version. With that pin bumped in step 3, pack BuildingBlocks at a fresh package version from the repository root (replace the example version with the next unused version):

   ```sh
   bash scripts/pack-building-blocks.sh 1.0.0-preview.2
   ```

   Make the new packages from `artifacts/packages/` available in the BuildingBlocks feed and the new contract package available in the trusted contract feed. Then update each package-based host's BuildingBlocks references and any direct contract pin to the corresponding new versions, and restore and test the host.

CI runs `bash scripts/verify-contracts-package.sh` once per run. It requires the package for the current project version in `nuget-feed/` and compares the DLL inside it byte-for-byte with a clean Release build from source using the pinned SDK.
