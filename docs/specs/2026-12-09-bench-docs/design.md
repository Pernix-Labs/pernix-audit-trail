---
status: approved
createdAt: 2026-12-09T00:25:51Z
updatedAt: 2026-12-09T00:28:08Z
approvedAt: 2026-12-09T00:28:08Z
---

# Design: Benchmarks, floor CI, docs and Architect follow-ups (P7)

**Spec ID:** 2026-12-09-bench-docs
**Requirements:** [requirements.md](./requirements.md)

## Overview

Five independent work streams, one PR:

1. **Benchmarks** (Req 1–2): three BenchmarkDotNet suites in `benchmarks/Pernix.AuditTrail.Benchmarks` (write, read, diff), a `plans` verb for `EXPLAIN`, PostgreSQL from env var or Testcontainers. Baseline in root `BENCHMARKS.md`.
2. **Floor CI** (Req 3): two new test projects in `AuditTrail.slnx` that link existing integration test sources and pin floors by `VersionOverride`, on `postgres:13.23`. pernix-ci `v1.0.1` `dotnet-test` auto-detects the one `.slnx` and runs every test project, so no `.github/` change.
3. **Line endings** (Req 4): `.gitattributes` with `*.sql text eol=lf`.
4. **Fixed test clock** (Req 5): one fixed base month in each DB test project, fixed-month partitions created by test DDL, no wall-clock month left in tests.
5. **Docs** (Req 6–7): README rewritten in outbox-relay structure, six pages under `docs/`, one XML doc sentence on `PostgreSqlAuditTrailReader`.

No change to packable project code, scripts, public API or `Directory.Packages.props` (G6).

## Rulings recorded (requirements approval, foreman, 2026-12-09)

- **Q1 → O1.** Fix every test that derives a month from the wall clock, PostgreSql and EF. No wall-clock month anywhere in tests. Applied: D6–D9.
- **Q2 → O1.** Second floor project: `Microsoft.EntityFrameworkCore.Relational` `8.0.10` + `Npgsql.EntityFrameworkCore.PostgreSQL` `8.0.10` + `Npgsql` `8.0.5` on PG 13. Docs state the EF package has no Npgsql dependency, `8.0.5` is only the test provider floor. Applied: D4, D12.
- **Q3 → O1.** `postgres:13.23`. Applied: D3, D4.

## Code Reuse Analysis

### Existing Components to Leverage
- **`PostgreSqlFixture` / `TestContainer` (both DB test projects)**: floor projects link `TestContainer.cs` and every other test source. Each floor project has its own 15-line `PostgreSqlFixture.cs` with `Image = "postgres:13.23"`, the only non-linked file.
- **`AuditDatabase` (both DB test projects)**: extended with fixed-month partitions (D7). Benchmarks copy its apply order (Scripts → partitions → privileges), not the class.
- **`FixedTimeProvider` (both DB test projects)**: becomes the only clock for writers that write rows in tests (D8).
- **`ReaderSeed.MidMonth`, `RedactionSql.At`**: rewired to the fixed base month (D6). Most of the 15 files that call them need no edit.
- **`CommittedScriptsTests`, `RepoFiles`**: unchanged. `.gitattributes` makes them safe on Windows.
- **`AllocationTests` document builders (`Pernix.AuditTrail.Unit.Tests`)**: diff benchmark documents follow the same generator idea (target byte size, reordered members). Copied into the benchmark project, not shared, because the benchmark project must not reference test projects.
- **Outbox relay `benchmarks/.../Program.cs` `PgEnvironment` pattern**: env var connection, else Testcontainers `postgres:17.11` started in the host process and handed to BenchmarkDotNet child processes through the same env var. Copied and adapted, never referenced.
- **Outbox `Client.EntityFrameworkCore.Floor.Integration.Tests`**: shape of the floor csproj (linked sources, `VersionOverride`).

### Integration Points
- **pernix-ci `v1.0.1` `actions/dotnet-test`**: `project` input empty → auto-detects the one `*.slnx` → runs every test project in it, MTP, TRX per project. New projects in `AuditTrail.slnx` run with no workflow change (Req 3 AC3).
- **`.github/release-units.yml`**: unchanged. Floor projects join unit `audittrail` through their `src/` project references (ADR 0001 D5).
- **Schema**: benchmarks and tests apply DDL only through `AuditTrailSchema.Scripts`, `ImmutabilityScripts`, privileges accessors, plus two test/bench-only DDL forms named here: fixed-month `CREATE TABLE … PARTITION OF` (tests, D7) and `DROP TRIGGER <prefix>_reserve_record` (write benchmark, D1).

## Architecture

```mermaid
graph TD
    subgraph CI["pernix-ci v1.0.1 dotnet-test (auto-detects AuditTrail.slnx)"]
        U[Unit.Tests]
        PG[PostgreSql.Integration.Tests<br/>postgres:17.11, Npgsql 10.0.3]
        EF[EntityFrameworkCore.Integration.Tests<br/>postgres:17.11, EF 10]
        PGF[PostgreSql.Floor.Integration.Tests<br/>postgres:13.23, Npgsql 8.0.3]
        EFF[EntityFrameworkCore.Floor.Integration.Tests<br/>postgres:13.23, EF 8.0.10, Npgsql 8.0.5]
    end
    PG -. linked *.cs .-> PGF
    EF -. linked *.cs .-> EFF
    PGF --> SPG[src/Pernix.AuditTrail.PostgreSql]
    EFF --> SEF[src/Pernix.AuditTrail.EntityFrameworkCore]
    subgraph Local["local only, Release"]
        B[Benchmarks host] -->|AUDITTRAIL_BENCH_CONNECTION or Testcontainers 17.11| DB[(PostgreSQL)]
        B --> W[WriteBenchmarks]
        B --> R[ReadBenchmarks]
        B --> D[DiffBenchmarks]
        B --> P[plans verb: EXPLAIN]
    end
    W & R & D & P --> BM[BENCHMARKS.md]
```

### Modular Design Principles
- One benchmark suite per file, one infrastructure concern per file (`BenchPostgres`, `ReadDataset`, `Documents`).
- Floor projects contain one own file each. Everything else is linked, so one test edit covers both legs.
- One doc page per concern.

## Components and Interfaces

### C1. Benchmark host (`benchmarks/Pernix.AuditTrail.Benchmarks`)
- **Purpose:** run suites, provide PostgreSQL, print plans.
- **Files:** `Program.cs` (extended), `Infrastructure/BenchPostgres.cs`, `Infrastructure/ReadDataset.cs`, `Infrastructure/Documents.cs`, `Suites/WriteBenchmarks.cs`, `Suites/ReadBenchmarks.cs`, `Suites/DiffBenchmarks.cs`, `Plans.cs`.
- **Interfaces:**
  - `dotnet run -c Release --project benchmarks/Pernix.AuditTrail.Benchmarks -- --filter '*WriteBenchmarks*'` (BenchmarkDotNet switcher, unchanged entry).
  - `dotnet run -c Release --project benchmarks/Pernix.AuditTrail.Benchmarks -- plans` → markdown `EXPLAIN (ANALYZE, BUFFERS)` for each read case at each dataset size to stdout.
  - `BenchPostgres`: `ConnectionVariable = "AUDITTRAIL_BENCH_CONNECTION"`. Unset and Docker available → host starts `postgres:17.11` (user `postgres`, bounded start as `TestContainer`), sets the variable for child processes, disposes at exit. Unset and no Docker → fail naming both options. `Describe()` returns server version for the run header.
  - Run header printed once: commit (`git rev-parse --short HEAD`), CPU, cores, RAM, OS, arch, runtime, GC mode, PostgreSQL version (Req 2 AC2).
- **Dependencies:** add `Testcontainers.PostgreSql`, `Npgsql` (central versions). Project reference `Pernix.AuditTrail.PostgreSql` (exists).
- **Reuses:** outbox `PgEnvironment` pattern, `TestContainer` start logic (copied).

### C2. `WriteBenchmarks` (Req 1 AC3–AC4)
- `[MemoryDiagnoser]`. Schema per `[GlobalSetup]`: `bench_<guid>`, `Scripts`, `create_partitions(1)`. Connection opened once.
- `[Params(256, 4096, 65536)] SnapshotBytes` (UTF-8 bytes of `after`; `before` same size, one member changed). `[Params(1, 10)] Entries`. `[Params(true, false)] ReserveTrigger`. `false` → setup runs `DROP TRIGGER <prefix>_reserve_record ON <table>` (D1).
- Entries built once in setup from `AuditSnapshot.FromUtf8`, so snapshot construction is excluded (constant bound already tested by `AllocationTests`).
- `[Benchmark(Baseline = true)] EmptyTransaction`: begin + rollback.
- `[Benchmark] Append`: begin, `AppendAsync(transaction, entry)` (`Entries = 1`) or `AppendAsync(transaction, list)` (`Entries = 10`), rollback (D2).
- Reports: allocated B/op (client), mean time as context. Trigger cost read as time delta `ReserveTrigger=true` − `false` at same size and count (D1).

### C3. `ReadBenchmarks` and `plans` (Req 1 AC5–AC7, AC9)
- `ReadDataset.EnsureAsync(rows)`: schema `bench_read_<rows>` reused when row count matches, else created: `Scripts`, `create_partitions(11)`, seed by one `INSERT … SELECT … FROM generate_series(1, rows)` spreading `created_at` evenly over the 12 months from DB `date_trunc('month', now())`, then `ANALYZE`.
- Distribution (`g` = series value): `subject_type` `order` (90%) / `customer` (10%); `subject_id` `t<g % 100>/o<g>` → prefix `t7` with separator `/` matches 1% of `order`; `scope` `NULL` when `g % 10 = 0` (10%), else `s<g % 50>`; `after` ≈ 512 B object, `before` NULL. No row of reserved shape.
- `[Params(100_000, 1_000_000)] Rows`. Window = 12 months. Page size 50.
- `[Benchmark] PrefixFirstPage`: `BySubjectIdPrefixAsync(…, "order", "t7", '/', window, NewestFirst, 50, null)`.
- `[Benchmark] PrefixNextPage`: same with the cursor of page 1.
- `[Benchmark] UnscopedFirstPage`: `ByScopesAsync(…, ["s1"], includeUnscoped: true, window, NewestFirst, 50, null)`.
- `[Benchmark] ScopedFirstPage`: same, `includeUnscoped: false` (control for the unscoped delta).
- `Plans.cs`: for each case and size calls the public reader with `auto_explain` loaded in the session (`LOAD 'auto_explain'`, `log_min_duration = 0`, `log_analyze`, `log_buffers`, `log_nested_statements`, `log_level = notice`), captures the plan from Npgsql `Notice` events, prints plan, rows removed by filter, shared buffers hit/read (D3). Reader SQL stays internal (G6). Needs superuser `LOAD`: true on local and Testcontainers servers, stated as bench prerequisite.
- **Finding rule (Req 1 AC9):** record a finding in `BENCHMARKS.md` "Unscoped branch" section and PR description WHEN `UnscopedFirstPage` mean at 1M ÷ mean at 100k > 15 (dataset ratio 10, +50% margin) OR plan at 1M shows `Rows Removed by Filter` > 100 × page size on the `scope IS NULL` branch. Finding = numbers + plan excerpt + "candidate: partial index on `(created_at, id) WHERE scope IS NULL`, additive script, Architect decision". No index added (NG2).

### C4. `DiffBenchmarks` (Req 1 AC8, AC11)
- `[MemoryDiagnoser]`, no database.
- `[Params(Flat, Nested, KeyedArray, UnkeyedArray)] Shape`, `[Params(1024, 102400)] Bytes`, `[Params(Equal, One, Ten)] Change`.
  - `Flat`: one object, string/number/bool members. `Nested`: objects 3 levels deep. `KeyedArray`: `/items` array of objects with `id`, options `AuditDiffOptions.CreateBuilder().KeyArray("/items", "id")`. `UnkeyedArray`: same array, `AuditDiffOptions.None`.
  - `Equal`: same members, different member order (exercises `jsonb`-style order independence). `One`: one leaf changed. `Ten`: 10% of leaves changed.
- `Documents` generator: deterministic (fixed seed), target byte size ± 128 B, as `AllocationTests`.
- `[Benchmark] CompareUtf8`, `[Benchmark] AreSameUtf8`.
- Budgets = measured B/op recorded in `BENCHMARKS.md`. No unit test change (NG9).

### C5. `BENCHMARKS.md` (Req 2)
Sections copied in structure from outbox `BENCHMARKS.md`: intro (commit, date, link to history section), "What is measured and why" (write path is the hot path, direction point 9, Principle 4, metric is allocated bytes, time is context), suite table (`Suite | Measures | Unit | Needs`), "Results" (median of 3 runs, spread = max − min): write (B/op and time per size × entries), `V003` trigger delta (time), reads (B/op, time, plan shape per size), unscoped finding if triggered, diff (B/op per shape × size × change), "Environment" (Req 2 AC2), "Method" (commands, prerequisites, `auto_explain`), "History" (one row per recorded run).

### C6. Floor projects (Req 3)
- `tests/Pernix.AuditTrail.PostgreSql.Floor.Integration.Tests/Pernix.AuditTrail.PostgreSql.Floor.Integration.Tests.csproj`:
  - `net10.0`, `OutputType Exe`, `RootNamespace` = main project's (`Pernix.AuditTrail.PostgreSql.Integration.Tests`).
  - `CentralPackageTransitivePinningEnabled=false` (D5).
  - `Npgsql` `VersionOverride="8.0.3"`, `Microsoft.Extensions.DependencyInjection.Abstractions` `VersionOverride="8.0.0"`, plus the main project's test packages at central versions.
  - `<Compile Include="..\Pernix.AuditTrail.PostgreSql.Integration.Tests\**\*.cs" Exclude="..\Pernix.AuditTrail.PostgreSql.Integration.Tests\PostgreSqlFixture.cs;..\Pernix.AuditTrail.PostgreSql.Integration.Tests\obj\**;..\Pernix.AuditTrail.PostgreSql.Integration.Tests\bin\**" LinkBase="Shared" />`.
  - Own `PostgreSqlFixture.cs`: copy of main fixture, `Image = "postgres:13.23"`.
  - Project reference `src/Pernix.AuditTrail.PostgreSql`.
- `tests/Pernix.AuditTrail.EntityFrameworkCore.Floor.Integration.Tests/…csproj`: same shape over EF test sources. `Microsoft.EntityFrameworkCore.Relational` `8.0.10`, `Npgsql.EntityFrameworkCore.PostgreSQL` `8.0.10`, `Npgsql` `8.0.5`, own `PostgreSqlFixture.cs` on `postgres:13.23`. References `src/Pernix.AuditTrail.EntityFrameworkCore` and `src/Pernix.AuditTrail.PostgreSql`.
- `AuditTrail.slnx`: both added under `/tests/`.
- **Exclusion rule (D10):** a linked file MAY be excluded from a floor project only when it fails for a test-only reason tied to version (PG 17 plan shape in `ReadPlanTests`, exact server message text, Npgsql 10-only test API with no 8.x equivalent). Each exclusion is one `Exclude` entry with a one-line XML comment naming the reason. A difference in package behaviour is escalated (Req 9 AC2), never excluded.

### C7. `.gitattributes` (Req 4)
```
# Byte-exact SQL: CommittedScriptsTests compares committed scripts to embedded package scripts.
*.sql text eol=lf
```
Index is all LF today (`git ls-files --eol`: 221 × `i/lf`), so `git add --renormalize .` yields no diff. No `* text=auto` (would widen scope to every file, D11).

### C8. Fixed test clock (Req 5)
- New `TestClock.cs` in `tests/Pernix.AuditTrail.PostgreSql.Integration.Tests` and `tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests`:
  - `Base = new DateTimeOffset(2025, 3, 15, 12, 0, 0, TimeSpan.Zero)`.
  - `MidMonth(int months = 0) => Base.AddMonths(months)`. `MonthStart(int months = 0)` = first day 00:00 UTC of that month.
- `ReaderSeed.MidMonth` → `TestClock.MidMonth`. `RedactionSql.At` follows through it.
- Static `Now` fields in `WriterPartitionTests`, `TransactionWriteTests`, `EnlistedWriteTests`, `NulRejectionTests`, `WriterReservedRecordTests` → `TestClock.MidMonth()`.
- EF `QueueCommitTests` line 90 → `TestClock.MidMonth()`.
- `AuditDatabase.CreateAsync` (PostgreSql): new parameter `int? fixedMonths` creating partitions for `TestClock.MonthStart(0..n)` by `CREATE TABLE {schema}.{prefix}_{yyyy_MM} PARTITION OF {table} FOR VALUES FROM ('{start:O}') TO ('{end:O}')`, same name and bound form as `<prefix>_create_partitions`. Runs after `Scripts`, before `ImmutabilityScripts`, so immutability `V001` adds `<prefix>_no_truncate` to them as to any existing partition. Existing `monthsAhead` (helper, DB clock) stays, default changes to `null`. Callers that write rows at fixed dates pass `fixedMonths`. Callers testing helper semantics keep `monthsAhead` (D7).
- `AuditDatabase` (EF): replaces `create_partitions(1)` with fixed partitions `MonthStart(0..1)`. `Writer(TimeProvider? timeProvider = null)` default → `new FixedTimeProvider(TestClock.MidMonth())`.
- Helper-relative tests (`PartitionFunctionTests`, `RedactionPartitionTests`, `ReservedRecordTriggerTests`): derive the month from DB `now()` read in the same statement as the helper call, `SELECT {create_partitions}(n), date_trunc('month', now() AT TIME ZONE 'UTC')`, and place rows relative to that value (D9).
- Any test that writes rows through a DI-resolved writer registers `FixedTimeProvider` in the container (writer D12 `TryAdd` keeps the adopter clock).

### C9. Docs (Req 6–7)
Files and contents:

| File | Content |
|---|---|
| `README.md` | Outbox structure (Req 6 AC5): tagline, at a glance, contents, why, packages & installation (with tested-versions table, Req 3 AC7), quick start (create table, register, append, read), how it works, guarantees (Req 6 AC1–AC4), performance (link `BENCHMARKS.md`), documentation (links every page), development, license. |
| `docs/redaction.md` | Req 7 AC1. |
| `docs/partitions.md` | Req 7 AC2. Alert recipe: periodic `SELECT <prefix>_partition_headroom()`, alert below N months, run `<prefix>_create_partitions(N)` from a job. Retention: `ALTER TABLE … DETACH PARTITION` then `DROP TABLE`, adopter tooling, not blocked by immutability. |
| `docs/reads.md` | Req 7 AC3. |
| `docs/migrations.md` | Req 7 AC4. EF: one migration per script, `migrationBuilder.Sql(script.Sql)` from `AuditTrailSchema.Scripts`. DbUp: `WithScripts` from accessor. Flyway: committed `Vnnn__name.sql` files rendered for the adopter table. Sample xUnit test comparing committed files to accessor output byte for byte. |
| `docs/siem.md` | Req 7 AC5. One transaction: `AppendAsync(transaction, entry)` and outbox `PublishAsync(transaction, …)`. No package dependency between blocks. |
| `docs/efcore.md` | Req 7 AC6 + D12 note. |

Tested-versions table (README):

| Item | Tested |
|---|---|
| PostgreSQL | 13.23 (floor leg), 17.11 (all suites) |
| Npgsql (PostgreSql package) | 8.0.3 (floor), 10.0.3 |
| EF Core Relational (EF package) | 8.0.10 (floor, with `Npgsql.EntityFrameworkCore.PostgreSQL` 8.0.10 and Npgsql 8.0.5 as test provider), 10.0.14 |
| Runtime | `net8.0` asset, tests on .NET 10 |

### C10. Cursor XML sentence (Req 6 AC6)
`PostgreSqlAuditTrailReader` class `<remarks>`, after "A cursor is bound to this reader's table, read, filters, window and direction.": "The table is compared as written, so a cursor issued for <c>audit</c> is rejected with <see cref=\"AuditInvalidCursorException\"/> by a reader for <c>public.audit</c>." No existing test pins this (`CursorRejectionTests` has no qualified/unqualified case). One test added to `CursorRejectionTests`: page from reader on `AuditTable.Parse("<table>")`, cursor passed to reader on `AuditTable.Parse("<schema>.<table>")` throws `AuditInvalidCursorException` (D13).

## Data Models

### Read benchmark dataset
```
bench_read_<rows>.audit_trail (Scripts, 12 monthly partitions from create_partitions(11))
- subject_type: 'order' (90%) | 'customer' (10%)
- subject_id:   't' || g % 100 || '/o' || g
- scope:        NULL when g % 10 = 0, else 's' || g % 50
- action 'updated', actor_id 'bench', state_schema 1
- before NULL, after ~512 B object (no "$redaction")
- created_at:   month_start + (g / rows) * 12 months
```

### Diff document
```
Shape × Bytes × Change, deterministic seed
- Flat | Nested(3) | KeyedArray(/items, id) | UnkeyedArray(/items)
- 1 KiB | 100 KiB (±128 B)
- Equal (reordered) | One leaf | 10% of leaves
```

## Decisions

- **D1. Trigger cost = server time delta, measured by dropping the trigger in a bench-only schema.** `<prefix>_reserve_record` runs in PostgreSQL. Client allocations are equal with and without it, so B/op cannot show it. `WHEN` clause means ordinary rows never call PL/pgSQL; delta expected near noise. `BENCHMARKS.md` states this. Alternative rejected: server-side `pg_stat_user_functions` (shows zero calls for ordinary rows by design, says nothing about `WHEN` cost).
- **D2. Write benchmark rolls back.** Keeps table size constant across iterations, so time does not drift with growth. Insert and trigger still execute. Stated in `BENCHMARKS.md`.
- **D3. Plans via `auto_explain` notices.** Reader SQL stays internal (G6). `LOAD` needs superuser, available on local and Testcontainers servers. Alternative rejected: `InternalsVisibleTo` for the benchmark (changes a packable assembly).
- **D4. Floor legs = test projects, not workflow matrix.** pernix-ci `dotnet-test` runs every project in the `.slnx`. No `.github/` change, no escalation needed (Req 3 AC4). Same pattern as outbox floor project.
- **D5. Floor projects turn off transitive pinning.** With pinning on, central `Microsoft.Extensions.DependencyInjection.Abstractions` `10.0.14` and other central versions would lift transitive floors. Off → floors as declared. Same setting as the EF package (ADR 0001 D3).
- **D6. Fixed base month 2025-03, in the past.** A past month can never be created by the helper from DB `now()`, so fixed-month partitions never collide with helper partitions. Windows with `to = now` still contain it.
- **D7. Two partition paths in `AuditDatabase`.** `fixedMonths` (test DDL, deterministic) for row-routing tests. `monthsAhead` (helper, DB clock) only for tests of helper semantics. Keeps helper coverage honest.
- **D8. Fixed clock for every row-writing writer in tests.** EF `AuditDatabase.Writer` default and DI-registered writers included. Only guard tests that never write keep `TimeProvider.System`.
- **D9. Helper-relative month read from DB in the helper's statement.** `now()` is constant within a transaction, so helper partitions and row dates agree whatever the wall clock.
- **D10. Floor exclusions only for test-only version differences** (C6). Package behaviour differences escalate.
- **D11. `.gitattributes` scoped to `*.sql`.** Only byte-exact files. No repo-wide normalization.
- **D12. Docs state EF package has no Npgsql dependency.** Npgsql `8.0.5` in the EF floor project is only the test provider floor required by `Npgsql.EntityFrameworkCore.PostgreSQL` `8.0.10` (Q2 ruling).
- **D13. Pin the table-text cursor binding with a test** before documenting it (Req 9 AC2: docs match code).

## Error Handling

### Error Scenarios
1. **No PostgreSQL for benchmarks:** `BenchPostgres` fails before any suite with message naming `AUDITTRAIL_BENCH_CONNECTION` and Docker. Diff suite still runs.
2. **`LOAD 'auto_explain'` denied:** `plans` verb fails naming superuser requirement. BDN suites unaffected.
3. **Floor test fails on package behaviour (script on PG 13, Npgsql 8 API at runtime):** worker escalates (Req 9). No exclusion, no code fix in this spec.
4. **Floor package trips high advisory:** restore fails. Worker escalates (Req 3 AC8). No suppression.
5. **Unscoped finding triggered:** recorded per C3. No index.
6. **Docs reveal API gap:** escalate (Req 9 AC1).

## Testing Strategy

### Unit Testing
- No new unit tests (NG9). Diff budgets live in `BENCHMARKS.md`.

### Integration Testing
- Full existing suites pass on `postgres:17.11` after clock changes.
- Floor projects run linked suites on `postgres:13.23` with floors; Req 3 AC2 coverage (writer four members, partition-missing, every read kind, paging, schema apply incl. `V003` and immutability `V002`, both privileges scripts, redaction with trigger installed and absent) is satisfied by the linked files. Any exclusion is listed in the PR description.
- New `CursorRejectionTests` case (D13).
- Determinism check: `rg -n "UtcNow|DateTime\.Now|TimeProvider\.System" tests` returns only: `FixedTimeProvider` member names, guard tests constructing a writer that never writes, `RegistrationTests` asserting the registered default, `RedactionConcurrencyTests` elapsed-time deadline. Listed in PR description.

### End-to-End Testing
- CI on the PR shows TRX for five test projects, floor projects included.
- `.gitattributes`: `git add --renormalize . && git status --porcelain` empty. On a Windows checkout (`core.autocrlf=true`) or simulated by `git -c core.autocrlf=true checkout` in a scratch clone: `CommittedScriptsTests` passes, `file docs/schema/postgresql/*.sql` reports no CRLF.
- Benchmarks: all suites run once locally in Release, 3 runs recorded, `BENCHMARKS.md` filled.
- Docs: every code sample checked by review against public API at merge commit (NG8). Every README link resolves.

## Risks

- **R1.** Mandatory `V003` or immutability `V002` may use a construct missing in PG 13. P3 probe F1–F7 predates P6. Impact: floor leg fails, needs a script change (out of scope) → escalate. Check first task.
- **R2.** Shared test sources may use Npgsql 9/10-only API. Mitigation: rewrite the test call to API present in 8.0.3 (test-only edit), else D10 exclusion.
- **R3.** CI time roughly doubles for DB tests (two more containers). Acceptable, tests run per project in parallel.
- **R4.** Trigger delta (D1) may be within noise. Reported as such, with spread.
- **R5.** `auto_explain` notices format differs across PG versions. Bench runs on 17.11 only.

## Links

- ADRs: `pernix-architecture/adr/0001-transactional-row-writer-pattern.md` (point 4 clarification and 2026-12-09 amendment, point 5), `docs/adr/0001-repository-layout-and-release-unit.md` (D3, D4, D5, D6)
- Direction: `pernix-architecture/blocks/audit-trail.md` points 6, 8, 9
- Principles: `pernix-architecture/PRINCIPLES.md` 4, 5
- Related specs: `docs/specs/2026-12-08-postgresql-writer/` (D12, D13, R1), `docs/specs/2026-12-08-postgresql-query/` (F7, F9, D13), `docs/specs/2026-12-08-efcore-integration/` (NG5), `docs/specs/2026-12-09-redaction/`
- Style: `pernix-outbox-relay` `README.md`, `BENCHMARKS.md`, `docs/development.md#measuring-allocations`, `client/tests/Pernix.OutboxRelay.Client.EntityFrameworkCore.Floor.Integration.Tests`
- pernix-ci `v1.0.1` `actions/dotnet-test/action.yml` (`project` auto-detect)
