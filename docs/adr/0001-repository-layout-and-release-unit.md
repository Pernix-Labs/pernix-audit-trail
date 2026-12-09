# 0001. Lay the repository out as one library release unit on pernix-ci

**Status:** Accepted
**Date:** 2026-12-08
**Deciders:** foreman, within the Pernix Architect direction (pernix-architecture/blocks/audit-trail.md)
**Related:** `pernix-architecture/PRINCIPLES.md`, `pernix-architecture/blocks/audit-trail.md`, `pernix-architecture/blocks/ci.md`, `pernix-architecture/adr/0001-transactional-row-writer-pattern.md`, `pernix-outbox-relay/docs/adr/0013-adopt-pernix-ci-and-tag-only-versions.md`

## Context

`pernix-audit-trail` starts empty. The direction (`blocks/audit-trail.md`) fixes three packages: `Pernix.AuditTrail` (contracts, diff engine, no dependencies), `Pernix.AuditTrail.PostgreSql` (writer, query service, schema scripts, on Npgsql and DI abstractions) and `Pernix.AuditTrail.EntityFrameworkCore` (commit-time queue, interceptor, on EF Core Relational). The reference repository is `pernix-outbox-relay`. Its producer client packages, which follow the same transactional row-writer pattern, live under `client/` next to a relay service under `src/`. This repository has no service and no image.

## Decision

The repository holds one library release unit, laid out like the outbox relay's `client/` tree but at the repository root.

- **Layout (D1).** `src/<Package>`, `tests/<Package>.<Kind>.Tests`, `benchmarks/Pernix.AuditTrail.Benchmarks`, one `AuditTrail.slnx`. The settings of the reference `client/Directory.Build.props` (single `net8.0` target, `CheckEolTargetFramework=false`, package metadata) and `client/Directory.Build.targets` (assets file copied for a package graph guard) move into the root `Directory.Build.props` and `Directory.Build.targets`, merged with the reference root settings (`TreatWarningsAsErrors`, nullable, `NuGetAuditMode=all`, `NuGetAuditLevel=high`, `IsPackable=false` by default). `global.json`, `NuGet.Config`, `.gitignore`, `src/.editorconfig` and `.pre-commit-config.yaml` are copied from the reference.
- **Deviations from the reference layout (D2).**
  - No `client/` folder, because every project is a client-side library. Paths are one level shorter than the reference `client/` paths.
  - One test project per package (`Pernix.AuditTrail.Unit.Tests`, `Pernix.AuditTrail.PostgreSql.Integration.Tests`, `Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests`) instead of one shared client unit test project. Each package gets a test project that references it directly.
  - No `Shared/` linked source, no `sql/` folder, no `tests/contract-vectors/`. They arrive with the code that needs them.
  - No `Dockerfile`, `.dockerignore` and no `retention.yml`, because there is no image.
  - `PackageLicenseExpression` `MIT` and `PackageProjectUrl` are set in the package metadata. The reference sets neither.
- **Package dependency floors (D3).** Packable projects reference their providers with a `VersionOverride` floor, as the reference client does: Npgsql `8.0.3`, `Microsoft.Extensions.DependencyInjection.Abstractions` `8.0.2` (raised from `8.0.0`: Npgsql `8.0.3` pulls `Microsoft.Extensions.Logging.Abstractions` `8.0.3`, which needs `8.0.2` or later, so `8.0.0` fails restore with NU1605), `Microsoft.EntityFrameworkCore.Relational` `8.0.10`. `Directory.Packages.props` holds the versions test and benchmark projects use. The EF Core package turns off transitive pinning so test-only versions never reach its nuspec. No project references a `Pernix.*` package.
- **Tests (D4).** Test projects target `net10.0` and run the `net8.0` package assets on the CI runner's runtime, on xunit v3 and Microsoft.Testing.Platform. PostgreSQL tests start `postgres:17.11` through Testcontainers in an assembly fixture with a bounded start, copied from the reference. The pernix-ci `dotnet-test` block runs them on the GitHub runner's Docker.
- **Release unit (D5).** `.github/release-units.yml` declares one packages-only unit `audittrail` with the three packages. Test projects join it through their project references. The benchmark project is in no unit and stays out of CI.
- **CI/CD (D6).** `.github/workflows/ci.yml` and `cd.yml` are the pernix-ci `v1.0.1` templates, as in the reference. Only header comments, the repository name and the pernix-ci ref differ. Versions come only from `audittrail/vX.Y.Z[-pre]` tags on `main`. Packages publish to nuget.org by Trusted Publishing from `cd.yml` environment `release`.
- **No release before implementation (D7).** The projects build empty so the solution, CI and test infrastructure exist before the first feature. Principle 1 forbids empty packages, so no `audittrail/v*` tag is pushed until each of the three packages has an implementation.

## Alternatives considered

- **Keep the `client/` prefix.** It separates client packages from a relay service in the reference. Here there is nothing to separate from, so the prefix only lengthens paths.
- **One shared unit test project, as the reference client has.** It would join every package and makes the per-package scaffold harder to see. A shared project can still be added when cross-package tests need one.
- **One release unit per package.** The three packages share one contract and one schema and are released together. Separate units would let them drift apart.
- **Tests on `net8.0`.** The CI runner sets up only the SDK from `global.json`, so a `net8.0` test host would need an extra runtime install. The reference made the same call.
- **Pin pernix-ci by sha or by the moving `v1`.** Rejected for the reasons in relay ADR 0013: a tag pin keeps the files template-identical, and `v1` is forbidden for Trusted Publishing callers.

## Consequences

- Release is one tag push, `audittrail/vX.Y.Z`, which packs and pushes all three packages.
- No file in the repository holds a version.
- A high-severity advisory in any package fails restore until it is pinned in `Directory.Packages.props`.
- PostgreSQL tests need Docker locally and in CI.
- The nuget.org Trusted Publishing policy (owner `Pernix-Labs`, repository `pernix-audit-trail`, workflow `cd.yml`, environment `release`), the `release` environment and the `NUGET_USER` variable must be set up in repository settings before the first tag.
- The benchmark project has no CI build coverage. A benchmark that stops compiling is found locally.
