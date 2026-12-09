---
status: approved
createdAt: 2026-12-09T00:20:43Z
updatedAt: 2026-12-09T01:05:20Z
approvedAt: 2026-12-09T01:05:20Z
---

# Requirements: Benchmarks, floor CI, docs and Architect follow-ups (P7)

**Spec ID:** 2026-12-09-bench-docs
**Author:** Architect (Orca task task_b62e3b212966)

## Introduction

P7 of Pernix.AuditTrail v1. Last spec before first `audittrail/v*` tag. Delivers: benchmark baseline (write path, reads, diff), PostgreSQL 13 + Npgsql `8.0.3` floor proof in CI, repo hygiene (`.gitattributes`, deterministic month-boundary test), adopter docs (README + `docs/`, style of `pernix-outbox-relay`). No feature, schema or API change. One PR to `main`.

Current state (merged P1–P6):
- Packages implemented: core (contracts, diff, read contract), PostgreSql (writer, reader, mandatory `V001`–`V003`, immutability `V001`–`V002`, `PrivilegesScript`, `RedactionPrivilegesScript`), EF Core (queue, interceptor, bypassed-commit guard).
- `benchmarks/Pernix.AuditTrail.Benchmarks`: BenchmarkDotNet host, no benchmarks. Out of every release unit and CI (ADR 0001 D5).
- CI: `.github/workflows/ci.yml` = pernix-ci `v1.0.1` template, runs every test project on `postgres:17.11` (Testcontainers) with central Npgsql `10.0.3`. Floors (PG 13, Npgsql `8.0.3`) rest on P3 probe F1–F7 only (writer design D13, R1).
- No `.gitattributes`. `CommittedScriptsTests` compares `docs/schema/postgresql/**` to package scripts byte for byte.
- Several PostgreSql integration tests derive month from `DateTimeOffset.UtcNow` while partitions come from DB `now()` (writer journal: skipped nit "month-boundary test window").
- README: status + package table only. `docs/` holds `adr/`, `schema/`, `specs/` only.

## Alignment with Product Vision

Direction `blocks/audit-trail.md` point 9 (benchmark baseline, snapshot size vs write cost), point 6 (README states real guarantee), point 8 (app-clock ordering documented), "Does not own" (SIEM recipe, retention by adopter tooling). Principle 4 (performance claim needs measurement, baseline recorded, benchmarks not a CI gate). Principle 5 (guarantees and non-goals in README). ADR 0001 point 5 (EF migrations, DbUp, Flyway docs with committed-files test). ADR 0001 point 4 clarification and 2026-12-09 amendment (document EF residual gaps).

## Goals

- **G1.** `BENCHMARKS.md` at repo root records allocation-focused baseline for write path vs snapshot size (incl. `V003` reserve-record trigger cost), wide-window prefix read, unscoped read, diff engine. Hardware, OS, runtime, PostgreSQL version and commit stated.
- **G2.** CI proves the package works on PostgreSQL 13 with Npgsql `8.0.3` on every PR, inside the pinned pernix-ci `v1.0.1` template.
- **G3.** Committed-scripts drift test passes on Windows checkout with `core.autocrlf=true`.
- **G4.** Month-boundary test result independent of wall-clock date.
- **G5.** README + `docs/` let an adopter install, create schema, write, read, redact, partition, migrate and compose SIEM shipping without reading source, and state real guarantees, residual gaps and costs.
- **G6.** No public API, schema script, package split or storage change. Only change under `src/` is XML docs (Req 6 AC6).
  - **Amendments.** Foreman ruling 2026-12-09: only `src/` changes besides Req 6 AC6 XML sentence are one `InternalsVisibleTo` line per floor test project: `src/Pernix.AuditTrail.PostgreSql/Pernix.AuditTrail.PostgreSql.csproj` (for `Pernix.AuditTrail.PostgreSql.Floor.Integration.Tests`), `src/Pernix.AuditTrail.EntityFrameworkCore/Pernix.AuditTrail.EntityFrameworkCore.csproj` (for `Pernix.AuditTrail.EntityFrameworkCore.Floor.Integration.Tests`). No public API change. Declared `Microsoft.Extensions.DependencyInjection.Abstractions` floor stays `8.0.0`. PostgreSql floor test project overrides it to `8.0.2` test-only, because test tooling (Testcontainers/SSH.NET) pulls `Microsoft.Extensions.Logging.Abstractions` `8.0.3`. Docs state `8.0.0` declared, `8.0.2` exercised.

## Non-goals

- **NG1.** New features, schema scripts, API changes. Escalate if docs reveal a needed one (Req 9).
- **NG2.** New index for unscoped read branch. Human takes any partial-index proposal to Architect as later additive script (Req 1 AC9).
- **NG3.** Retention scheduling, partition drop tooling. Adopter-owned (direction "Does not own").
- **NG4.** Hash chains, tamper evidence. v1 non-goal.
- **NG5.** Release tagging, nuget.org Trusted Publishing setup. Human act after merge.
- **NG6.** Benchmarks in CI, allocation gates. Principle 4: tool, not gate. ADR 0001 D5.
- **NG7.** `.NET` redaction wrapper, package dependency on `pernix-outbox-relay`. Redaction NG4, direction "Does not own".
- **NG8.** Compiled doc-snippet test project (outbox `Client.Docs.Unit.Tests` equivalent). Not in Architect scope list. Snippets checked by review only.
- **NG9.** Changes to existing allocation unit tests (`AllocationTests`, `NulGuardAllocationTests`, `ReservedRecordGuardAllocationTests`). They assert constant bounds, not measured budgets. Kept as is.

## Requirements

### Requirement 1: Benchmarks

**User Story:** As maintainer, I want a recorded allocation baseline for write, read and diff, so that later changes to hot paths are measured against numbers, not claims.

#### Acceptance Criteria

1. Benchmarks SHALL live in `benchmarks/Pernix.AuditTrail.Benchmarks` and run locally in Release only. Project SHALL stay out of every release unit and CI (ADR 0001 D5).
2. Every benchmark SHALL report allocated bytes per operation (`MemoryDiagnoser`). Time SHALL be reported as context only.
3. Write benchmark SHALL measure one `PostgreSqlAuditTrailWriter` append in a transaction against real PostgreSQL for at least three snapshot sizes (design names sizes, smallest ≤ 1 KiB, largest ≥ 64 KiB), single-entry and list append.
4. Write benchmark SHALL isolate the cost of mandatory `V003` `<prefix>_reserve_record` trigger: same append with trigger present and with trigger removed (benchmark-only DDL, never shipped), ordinary rows (not reserved shape).
5. Read benchmark SHALL measure subject-id prefix read with top-N sort over a wide window (design names row count and window, at least one month and ≥ 100k rows across ≥ 2 partitions).
6. Read benchmark SHALL measure unscoped branch (scope set containing `NULL`) on same wide window and dataset.
7. Read benchmarks SHALL record, per case, `EXPLAIN (ANALYZE, BUFFERS)` plan shape (scan type, sort node, rows examined) at ≥ 2 dataset sizes, so growth is visible.
8. Diff benchmark SHALL measure `AuditDiff.CompareUtf8` and `AuditDiff.AreSameUtf8` on representative documents: flat, nested, keyed array (`AuditDiffOptions` element key), unkeyed array, equal and changed, at ≥ 2 sizes.
9. IF unscoped branch cost grows superlinearly in dataset size, or examines rows outside requested scope set at scale THEN deliverable SHALL record finding in `BENCHMARKS.md` and PR description and SHALL NOT add or change an index.
10. Benchmarks SHALL apply DDL only through package accessors (`AuditTrailSchema.Scripts`, `ImmutabilityScripts`), except removal DDL of AC4.
11. Measured allocation budgets SHALL live in `BENCHMARKS.md` only. No new unit test SHALL assert a measured byte count.

### Requirement 2: Recorded baseline

**User Story:** As adopter, I want the cost of auditing stated with how it was measured, so that I can size it for my workload.

#### Acceptance Criteria

1. Repo root SHALL have `BENCHMARKS.md`, structure as `pernix-outbox-relay/BENCHMARKS.md`: what is measured and why, verb/suite table, results, method, history.
2. `BENCHMARKS.md` SHALL state commit, date, CPU, core count, RAM, OS, architecture, .NET runtime, PostgreSQL version and where PostgreSQL ran (container, local).
3. `BENCHMARKS.md` SHALL state run count and statistic (median, spread) per table.
4. `BENCHMARKS.md` SHALL record write cost per snapshot size, `V003` trigger delta, prefix read, unscoped read (with AC1.9 finding if triggered), diff per document shape and size.
5. `BENCHMARKS.md` SHALL give exact command to rerun each suite.
6. README SHALL link `BENCHMARKS.md` from a Performance section.

### Requirement 3: Floor CI

**User Story:** As adopter on PostgreSQL 13 or Npgsql 8, I want the stated floors tested on every PR, so that the minimums are a fact, not a probe.

#### Acceptance Criteria

1. CI SHALL run, on every PR and push to `main`, a test suite against `postgres:13.x` (design pins tag) with `Npgsql` resolved to `8.0.3` for the PostgreSql package.
2. Floor suite SHALL cover writer (all four append members, partition-missing error), reader (every read kind, keyset paging), schema apply (mandatory `V001`–`V003`, immutability `V001`–`V002`, both privileges scripts) and redaction (`<prefix>_redact` with trigger installed and absent).
3. Floor suite SHALL run through pernix-ci `v1.0.1` template unchanged: a test project in `AuditTrail.slnx` picked up by template `dotnet-test`, as outbox `Client.EntityFrameworkCore.Floor.Integration.Tests`.
4. IF floor proof needs template support or a `.github/` change beyond what the template allows THEN worker SHALL escalate before changing `.github/`.
5. Floor test project SHALL share test sources with existing integration tests by link, not copy, and SHALL pin floors by `VersionOverride` without changing `Directory.Packages.props` central versions.
6. WHEN floor suite fails THEN CI SHALL fail (same gate as other test projects).
7. Docs SHALL state tested versions: PostgreSQL 13.x and 17.11, Npgsql `8.0.3` and central version, as outbox `client-packages.md` table.
8. Floor project SHALL keep `NuGetAuditMode=all`, `NuGetAuditLevel=high`. IF floor version trips a high advisory THEN worker SHALL escalate, not suppress.

### Requirement 4: Line endings

**User Story:** As contributor on Windows, I want committed scripts checked out byte-exact, so that the drift test does not fail on `autocrlf`.

#### Acceptance Criteria

1. Repo root SHALL have `.gitattributes`.
2. WHEN checked out with `core.autocrlf=true` THEN files under `docs/schema/postgresql/` and embedded `src/Pernix.AuditTrail.PostgreSql/Sql/**` SHALL have LF line endings (`eol=lf`).
3. `CommittedScriptsTests` SHALL pass on such checkout without change to the test or the scripts' bytes.
4. Adding `.gitattributes` SHALL NOT change bytes of any committed file in the index (verified by `git add --renormalize .` producing no diff).

### Requirement 5: Deterministic month-boundary test

**User Story:** As maintainer, I want tests that never fail because a run crosses a month boundary, so that CI is green on the 1st as on the 15th.

#### Acceptance Criteria

1. Month-boundary test SHALL take every `created_at` from a fixed date or a fixed `TimeProvider` (`FixedTimeProvider`), never `DateTimeOffset.UtcNow` or `DateTime.UtcNow`.
2. Partitions the test needs SHALL be created for the fixed months, independent of DB `now()`.
3. WHEN wall-clock date is any day (first or last of month included) THEN test result SHALL be the same.
4. Test SHALL keep proving what it proves today: rows route by `created_at` month, uncovered month throws `AuditPartitionMissingException` and rolls back the business write.
5. Scope of "month-boundary test": per Q1.

### Requirement 6: Guarantees and identifiers (README)

**User Story:** As adopter, I want the real integrity guarantee and identifier rules stated up front, so that I do not assume more than the block gives.

#### Acceptance Criteria

1. README SHALL state: append-only for the app role, not tamper-evident against the database owner or a superuser (direction point 6).
2. README SHALL state privileges are the guarantee (app role INSERT + SELECT only), immutability trigger is optional, and `DETACH`/`DROP` of partitions is the sanctioned retention path and is not blocked.
3. README SHALL state `subject_id`, `actor_id` and `on_behalf_of` must be opaque identifiers, never e-mail addresses or names, because redaction cannot reach them (redaction NG1).
4. README SHALL state non-goals: tamper evidence, retention scheduling, SIEM shipping, automatic change capture.
5. README SHALL follow `pernix-outbox-relay/README.md` structure: tagline, at a glance, contents, why, packages and installation, quick start, how it works, performance, documentation, development, license. Content written for this repo, never linked to the relay.
6. `PostgreSqlAuditTrailReader` cursor XML docs (table-bound behaviour is PostgreSql-specific, core `IAuditTrailReader` unchanged) SHALL gain one sentence: cursor is bound to the table text as written, so a cursor from table `audit` used with `public.audit` is rejected (fails closed). Only `src/` change in this spec.

### Requirement 7: Adopter docs

**User Story:** As adopter, I want one doc per concern, so that each operational task has a page.

#### Acceptance Criteria

1. Redaction doc SHALL cover: calling `<prefix>_redact` with its arguments, definer/caller/app role model and `RedactionPrivilegesScript`, script order (mandatory `V003` before immutability `V002`), `"$redacted:<n>"` marker and caveats (equality visible within one subject, literal string indistinguishable), collapse of redacted objects and arrays into one change at their path, typed reads of redacted rows (typed deserialization of a marker into a non-string member fails, adopter reads raw or tolerates), erasing a person = one call per subject found via `IAuditTrailReader`, record rows (reserved shape, never redacted, `paths` and `comment` must hold no personal data), rows committed after redaction not redacted.
2. Partitions doc SHALL cover: `<prefix>_create_partitions(months_ahead)`, `<prefix>_partition_headroom()` and an alerting recipe on it, `AuditPartitionMissingException` as named missing-partition error, app clock vs DB clock skew at month boundary, and that a partition bounded by `MINVALUE` or `MAXVALUE` is not counted by `<prefix>_month_covered`.
3. Reads doc SHALL cover: read kinds, keyset paging and opaque cursor, no count, order by app clock (`created_at`) not commit order, cost notes for subject-id prefix read and unscoped branch citing `BENCHMARKS.md`, cursor binding to table text (Req 6 AC6).
4. Migrations doc SHALL cover EF Core migrations, DbUp and Flyway, each applying `Scripts`, `ImmutabilityScripts` and privileges scripts in order, plus the committed-files-equal-package-scripts test pattern (ADR 0001 point 5) with a sample test.
5. SIEM doc SHALL give recipe: publish through `pernix-outbox-relay` in the same transaction as the audit append. Documented composition only, no package dependency, no type from either block referencing the other.
6. EF Core doc SHALL list bypassed-commit residual gaps with exact cases (`GetDbTransaction().Commit()`, raw SQL `COMMIT`, `ExecuteUpdate`/`ExecuteDelete` outside EF transaction, disposed-transaction Warning only, older named savepoint keeps later rows, rebind after raw commit undetected), citing `pernix-architecture` ADR 0001 point 4 clarification and 2026-12-09 amendment.
7. Every code sample SHALL use only public API that exists at merge commit, with exact member names.
8. Docs SHALL follow `pernix-outbox-relay/docs/` style (one concern per page, tables for contracts, plain sentences) and SHALL copy, never link to, relay text. SIEM recipe MAY link relay repo as the composed block.
9. README Documentation section SHALL link every new doc page.

### Requirement 8: Process

**User Story:** As coordinator, I want commits and scope rules honoured, so that review stays clean.

#### Acceptance Criteria

1. One PR to `main`.
2. Commit with `[comment-verbosity-ok]` only when extra comment lines are public-API XML docs (Req 6 AC6). Other comment overflow SHALL be trimmed. Commits needing the token made by fresh worker sessions.
3. WHEN a test value trips secret scanning THEN worker SHALL rename it and SHALL NOT add `.gitleaksignore` entries.
4. Build SHALL pass with `TreatWarningsAsErrors`, benchmarks project included.

### Requirement 9: Escalation

**User Story:** As Architect, I want scope breaks raised before they land, so that direction points stay mine.

#### Acceptance Criteria

1. IF docs or benchmarks reveal need for a change to public API shape, package split, storage model, schema script, a direction point, or `.github/` workflows THEN worker SHALL escalate (`orca orchestration ask`) before making it.
2. IF documented behaviour differs from code THEN worker SHALL escalate, not document around it and not fix code.

## Non-Functional Requirements

### Code Architecture and Modularity
- Changes: `benchmarks/`, floor test project + `AuditTrail.slnx` entry, `.gitattributes`, month-boundary test, `README.md`, `BENCHMARKS.md`, `docs/*.md`, one XML doc sentence in `src/Pernix.AuditTrail.PostgreSql/PostgreSqlAuditTrailReader.cs`, one `InternalsVisibleTo` line each in `src/Pernix.AuditTrail.PostgreSql/Pernix.AuditTrail.PostgreSql.csproj` and `src/Pernix.AuditTrail.EntityFrameworkCore/Pernix.AuditTrail.EntityFrameworkCore.csproj` (G6 amendment).
- No new package reference in packable projects. Benchmark and floor projects MAY add test-only references via central versions or `VersionOverride`.

### Performance
- Baseline only, no target. Numbers are evidence for later changes (Principle 4).

### Security
- Docs state integrity limits (Req 6), opaque identifiers (Req 6 AC3), no personal data in record `paths`/`comment`.
- Benchmarks and docs samples use no real-looking credentials or personal data.

### Reliability
- Floor suite gates every PR (Req 3 AC6). Month-boundary test deterministic (Req 5).

### Usability
- Adopter reaches every operational task from README in one link.

## Open questions

1. [ ] **Q1 Month-boundary test scope.** Same wall-clock pattern (`static readonly Now = MidMonth(DateTimeOffset.UtcNow)` while partitions come from DB `now()`) sits in `WriterPartitionTests`, `TransactionWriteTests`, `EnlistedWriteTests`, `NulRejectionTests`, `WriterReservedRecordTests`, `ReaderSeed`, EF `QueueCommitTests`. A run crossing month end can fail any of them. O1 (recommended): fix all PostgreSql and EF tests that derive month from wall clock. O2: fix `WriterPartitionTests` only, as brief names one test.
2. [ ] **Q2 EF Core Relational floor.** Package floor is `8.0.10` (ADR 0001 D3), untested. EF NG5 said P7 owns floor matrix. `Npgsql.EntityFrameworkCore.PostgreSQL` `8.0.10` needs Npgsql ≥ `8.0.5`, so EF floor cannot share the Npgsql `8.0.3` project. O1 (recommended): second floor project, EF Relational `8.0.10` + Npgsql `8.0.5` on PG 13, as outbox. O2: PostgreSql floor only, EF floor stated as known gap in docs.
3. [ ] **Q3 Floor PostgreSQL tag.** O1 (recommended): `postgres:13.23` (outbox tested tag). O2: latest 13.x at implementation.

## Links

- Direction: `pernix-architecture/blocks/audit-trail.md` points 6, 8, 9, "Does not own"
- ADRs: `pernix-architecture/adr/0001-transactional-row-writer-pattern.md` (points 4, 5, clarifications, amendment 2026-12-09), `docs/adr/0001-repository-layout-and-release-unit.md` (D3, D5, D6)
- Principles: `pernix-architecture/PRINCIPLES.md` 4, 5
- Specs: `docs/specs/2026-12-08-postgresql-writer/` (D13, R1), `docs/specs/2026-12-08-postgresql-query/`, `docs/specs/2026-12-08-efcore-integration/` (NG5), `docs/specs/2026-12-09-redaction/` (NG1, NG2, NG9)
- Style: `pernix-outbox-relay/README.md`, `BENCHMARKS.md`, `docs/client-packages.md`, `client/tests/Pernix.OutboxRelay.Client.EntityFrameworkCore.Floor.Integration.Tests`
- Background: generic audit trail blueprint §10
