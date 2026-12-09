# Verification: Benchmarks, floor CI, docs and Architect follow-ups (P7)

**Spec ID:** 2026-12-09-bench-docs
**Task:** 16 Final verification
**Date:** 2026-12-09
**Commit verified:** `e6ec1e4` (branch `avataraps/spec-bench-docs`)
**Environment:** macOS 27.2.0 (darwin), .NET SDK `10.0.404`, Docker `29.10.1`

All checks pass. No task needs reopening.

## V1 Build

Command: `dotnet build AuditTrail.slnx -c Release --no-incremental`

Result: pass. `Build succeeded. 0 Warning(s) 0 Error(s)`.

## V2 Tests

Command, per project: `dotnet test --project tests/<project> -c Release --no-build`

| Project | Server | Total | Passed | Failed | Skipped |
|---|---|---|---|---|---|
| `Pernix.AuditTrail.Unit.Tests` | none | 333 | 333 | 0 | 0 |
| `Pernix.AuditTrail.PostgreSql.Integration.Tests` | `postgres:17.11` | 1011 | 1011 | 0 | 0 |
| `Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests` | `postgres:17.11` | 117 | 117 | 0 | 0 |
| `Pernix.AuditTrail.PostgreSql.Floor.Integration.Tests` | `postgres:13.23` | 1005 | 1005 | 0 | 0 |
| `Pernix.AuditTrail.EntityFrameworkCore.Floor.Integration.Tests` | `postgres:13.23` | 117 | 117 | 0 | 0 |

Result: pass. Both floor fixtures set `Image = "postgres:13.23"` in their `PostgreSqlFixture.cs`. The PostgreSql floor runs fewer tests than the main project because `ReadPlanTests.cs` is excluded (V6).

## V3 G6 source diff

Command: `git diff --stat main...HEAD -- src`

Result:

```
src/Pernix.AuditTrail.EntityFrameworkCore/Pernix.AuditTrail.EntityFrameworkCore.csproj | 1 +
src/Pernix.AuditTrail.PostgreSql/Pernix.AuditTrail.PostgreSql.csproj                   | 1 +
src/Pernix.AuditTrail.PostgreSql/PostgreSqlAuditTrailReader.cs                         | 3 ++-
```

Pass under the G6 amendment (requirements.md, foreman ruling 2026-12-09, commit `e9f55e3`). The reader change is the Req 6 AC6 XML sentence on cursor table-text binding. Each csproj adds one `InternalsVisibleTo` line for its floor test project. No public API change.

Command: `git diff --stat main...HEAD -- .github Directory.Packages.props docs/schema 'src/**/Sql/'`

Result: pass. Empty output.

## V4 Determinism

Command: `rg -n "UtcNow|DateTime\.Now|TimeProvider\.System" tests`

Result: pass. Every hit is in the allowed list (design Testing Strategy).

| Hit | Allowed category |
|---|---|
| `PostgreSql.Integration.Tests/FixedTimeProvider.cs:5,9,12` | `FixedTimeProvider` member names |
| `EntityFrameworkCore.Integration.Tests/FixedTimeProvider.cs:5,9,12` | `FixedTimeProvider` member names |
| `PostgreSql.Integration.Tests/WriterPartitionTests.cs:26` (`clock.UtcNow = next`) | `FixedTimeProvider` member |
| `PostgreSql.Integration.Tests/ReaderSeed.cs:43` (`clock.UtcNow = at`) | `FixedTimeProvider` member |
| `PostgreSql.Integration.Tests/TransactionWriteTests.cs:18` | Guard test, writer never writes |
| `PostgreSql.Integration.Tests/RegistrationTests.cs:85` | Asserts the registered default |
| `PostgreSql.Integration.Tests/RedactionConcurrencyTests.cs:96,100` | Elapsed-time deadline |

## V5 Line endings

Command: `git add --renormalize . && git status --porcelain`, run in a clean clone checked out at `e6ec1e4`.

Result: pass. Empty output. In the working tree the only entry was a pre-existing coordinator edit to `docs/specs/2026-12-09-bench-docs/journal.md`, unrelated to normalization.

## V6 For the PR description

Floor exclusions:

1. Task 6, PostgreSql floor: `ReadPlanTests.cs` is removed from the linked sources. `EXPLAIN (GENERIC_PLAN)` needs PostgreSQL 16, so the PG 17 plan-shape test cannot run on 13 (D10).
2. Task 7, EF Core floor: none. No shared test source needed an EF 8 rewrite.

Unscoped finding (task 11, `BENCHMARKS.md`): rule not met, no finding recorded and no index proposed. `UnscopedFirstPage` mean ratio 1M ÷ 100k = 0.82 (threshold 15). The `scope IS NULL` branch removes 378 rows by filter at 1M (threshold 5,000).

Determinism allowed hits: the V4 table.
