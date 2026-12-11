# 0011. Independent service and shared package publishing

- **Status:** Proposed
- **Date:** 2026-12-10
- **ARB ticket:** TO BE CREATED
- **Authors:** AB-490 implementation
- **Owning team:** Booking platform maintainers; release on-call owner TBD
- **Related ADRs:** [0001](0001-service-boundaries-and-strangler-migration.md), [0004](0004-contract-versioning-and-compatibility.md), [0020](0020-focused-building-blocks-packages.md), [0026](0026-versioned-integration-event-package.md)

## Context

The monolith's CI build and tests are not independently promotable releases for its extracted services. Shared packages already have local packaging conventions but no publication workflow. AB-490 adds versioned release artifacts without changing runtime topology or requiring the monolith to restore from a remote feed.

ARB triggers: **T6**, introducing Actions-to-registry write authorization for protected publication jobs; **T8**, shared release tooling and an organization-scoped artifact distribution path for the service and library maintainers.

## Decision

We will run path-filtered build and test workflows for the four hosts and gateway and validate images and shared packages on pull requests. Pushes to `main` and `devin/ab-488-v4` can publish SHA-tagged images. Only pushes to `main` can publish bumped NuGet package groups; integration pushes verify and pack them. Both destinations use GitHub Packages, with job-scoped permissions and repository-linked package metadata. Existing monolith CI and package restore remain in place. Deployment is a separate decision.

## Alternatives considered

| Alternative | Pros | Cons | Why rejected |
| --- | --- | --- | --- |
| Do nothing | No registry authorization | No independently consumable service artifacts | Does not meet the migration release requirement |
| Publish all services and packages on every push | Simpler orchestration | Unrelated rebuilds and duplicate package versions | Violates independent release and version bump semantics |
| Separate registries with long-lived credentials | Supports an external release platform | Extra credentials and administration | The repository's existing GitHub identity suffices |

## Architecture

```mermaid
C4Container
    title AB-490 artifact delivery
    Person(maintainer, "Booking maintainer")
    System_Boundary(repo, "Booking modular monolith repository") {
      Container(source, "Reviewed source and version files", "GitHub", "Service sources and local contract artifacts")
      Container(jobs, "Validation and publish jobs", "GitHub Actions", "Path-filtered builds, tests and package selection")
    }
    System_Ext(ghcr, "GitHub Container Registry", "SHA-tagged service images")
    System_Ext(nuget, "GitHub Packages NuGet feed", "Versioned contracts, protos and BuildingBlocks")
    Rel(maintainer, source, "Reviews and merges changes", "HTTPS / GitHub identity")
    Rel(source, jobs, "Triggers CI and supplies checkout", "GitHub push / PR; job token with contents read")
    Rel(jobs, ghcr, "Push verified image", "HTTPS OCI / job token with packages write")
    Rel(jobs, nuget, "Push bumped package versions", "HTTPS NuGet API / job token with packages write")
```

## Non-functional requirements

| NFR | Target | How met |
| --- | --- | --- |
| Availability SLO | TBD — release owner to confirm | Registry incidents affect publication, not running deployments |
| p95 latency | Runtime unchanged; release latency TBD | Service path filters and independent jobs |
| RPO / RTO | TBD — release owner to confirm | Source and package versions remain in Git; rerun failed publications |
| Peak load | TBD — release owner to confirm | One workflow per affected service plus the shared package workflow |
| Scaling model | GitHub-hosted runners | Each service builds and publishes independently |
| Data retention | TBD — release owner to confirm | Registry retention controls; immutable NuGet versions |

## Security & compliance

- **Data classification:** Source-derived images and libraries, without runtime records or deployment secrets.
- **Encryption at rest:** GitHub-managed storage; provider controls to be confirmed by ARB.
- **Encryption in transit:** HTTPS to both registries.
- **AuthN / AuthZ:** Only push jobs on approved branches can publish images; NuGet publishing is limited to pushes to `main`. Validation jobs have read permissions. Package visibility and consumer read access must follow repository and organization policy.
- **Secrets:** Ephemeral GitHub job token; no added long-lived credentials.
- **Audit logging:** GitHub Actions runs, commit SHA image tags, package versions, and GitHub package audit events as available.
- **Data residency / regions:** GitHub-managed; no new regional infrastructure. Release owner to confirm organization requirements.
- **Policy sections satisfied:** No cloud infrastructure requested; restrict publish privileges to their jobs and retain existing runtime network boundaries.
- **Threats considered:** PRs cannot publish artifacts; registry tokens are not placed in Docker build context or package config on disk.

## Cost

| Item | Assumption | Monthly estimate |
| --- | --- | --- |
| CI | Hosted minutes for affected service builds and packages | TBD — release owner to confirm usage and plan limits |
| Registries | Image and package storage plus downloads | TBD — release owner to confirm retention and transfer |
| **Total** | No provisioned infrastructure | **TBD** |

## Operations

- **On-call rotation:** Booking platform maintainers; named rotation TBD.
- **Runbook:** [Service and package pipelines](../../README.md#service-and-package-pipelines).
- **Dashboards / alarms:** GitHub Actions job summaries and registry publication history; routing TBD.
- **Rollback plan:** Redeploy the previous approved image digest when deployment is wired; revert consumer pins for packages. Fix contents under a new NuGet version rather than replacing a published version.
- **Migration / cut-over plan:** Merge and validate in the epic integration branch. Merge to main waits on ARB. This change does not route traffic or deploy services.

## Policy exceptions requested

| Rule | Resource | Justification | Compensating control | Expiry |
| --- | --- | --- | --- | --- |
| None | | | | |

## Consequences

- Positive: Services produce independent, traceable artifacts; consumers can pin shared versions.
- Negative / risks: Shared inputs trigger multiple builds; integration package versions cannot be installed from the registry until published from `main`.
- Follow-ups: Confirm registry visibility and access with the organization owner before rollout, and configure deployment separately.

## Open questions

- What are the release availability, recovery, capacity, retention, residency and cost targets, and who owns on-call and notifications?
