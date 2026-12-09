---
status: approved
createdAt: 2026-12-09T00:29:03Z
updatedAt: 2026-12-09T04:38:37Z
approvedAt: 2026-12-09T00:31:42Z
completedAt: 2026-12-09T04:38:37Z
---

# Tasks: Benchmarks, floor CI, docs and Architect follow-ups (P7)

**Spec ID:** 2026-12-09-bench-docs
**Requirements:** [requirements.md](./requirements.md)
**Design:** [design.md](./design.md)

<!--
Common rules for every task (each block repeats the ones it needs):
- Spec refs: docs/specs/2026-12-09-bench-docs/requirements.md (Req N ACm), design.md (C1–C10, D1–D13, R1–R5, rulings Q1–Q3).
- No change to src/ except task 5 (one XML doc sentence). No change to SQL scripts, public API, Directory.Packages.props, .github/. A needed change there → orca orchestration ask first (Req 9).
- R1 ruling (foreman): if mandatory V003 or immutability V002 fails on PG 13, ask before changing any SQL. Floor or script change goes to the Architect.
- Tests: net10.0, xunit v3, Testcontainers. PostgreSql tests: dotnet test --project tests/Pernix.AuditTrail.PostgreSql.Integration.Tests. EF tests: dotnet test --project tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests. Docker required.
- Build: dotnet build AuditTrail.slnx -c Release clean with TreatWarningsAsErrors.
- Comment-verbosity hook: commit with [comment-verbosity-ok] only when extra comment lines are XML docs on public API (plus spec-required notes). Other overflow: trim, never override.
- Secret scanning: never add .gitleaksignore entries. Rename test values that trip the scanner.
- Docs style: copy structure and tone of ~/sources/pernix-outbox-relay README.md, BENCHMARKS.md, docs/. Never link to or quote relay text, except the SIEM page may link the relay repo as the composed block.
- Commit only declared Files. No edits outside them.
-->

- [ ] 1 R1 probe: package scripts and suite on postgres:13.23 with Npgsql 8.0.3
  - Files: docs/specs/2026-12-09-bench-docs/r1-probe.md
  - Verify: r1-probe.md exists and states pass/fail per script and per failing test; no other file changed in git status
  - Purpose: design R1, foreman ruling. Surface PG 13 incompatibility of mandatory V003 / immutability V002 before floor work.
  - Steps:
    - Local only, never committed: in tests/Pernix.AuditTrail.PostgreSql.Integration.Tests set `PostgreSqlFixture.Image` to `postgres:13.23` and add `VersionOverride="8.0.3"` to its `Npgsql` reference. Run the whole project. Then `git checkout` both files.
    - Same for tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests with `postgres:13.23` only (no version change).
    - Write r1-probe.md: date, commit, image digest, Npgsql version, counts passed/failed, each failure with test name, SQLSTATE/message, class: (a) package script/behaviour on PG 13, (b) Npgsql 8 test-source API, (c) test-only expectation (plan shape, message text), (d) wall-clock month flake.
  - Acceptance:
    - IF any (a) failure THEN orca orchestration ask with r1-probe.md content before finishing; no SQL edit.
    - (b)/(c) listed as input for tasks 6–7. (d) listed as input for tasks 3–4.

- [ ] 2 .gitattributes for byte-exact SQL
  - Files: .gitattributes
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 4, design C7, D11.
  - Steps:
    - Create .gitattributes exactly:
      ```
      # Byte-exact SQL: CommittedScriptsTests compares committed scripts to embedded package scripts.
      *.sql text eol=lf
      ```
  - Acceptance:
    - `git add --renormalize . && git status --porcelain` shows only .gitattributes.
    - Scratch clone with `git -c core.autocrlf=true clone`: `file docs/schema/postgresql/*.sql src/Pernix.AuditTrail.PostgreSql/Sql/**/*.sql` reports no CRLF; `dotnet test --project tests/Pernix.AuditTrail.PostgreSql.Integration.Tests --filter-class '*CommittedScriptsTests'` passes there (Req 4 AC3).

- [ ] 3 Fixed test clock: PostgreSql integration tests
  - Deps: 1
  - Files: tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/TestClock.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/AuditDatabase.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/CursorRejectionTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/EnlistedWriteTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ExactSubjectReadTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/FixedTimeProvider.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ImmutabilityTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/NulRejectionTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/PagingTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/PartitionFunctionTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/PrefixReadTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/PrivilegesTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReaderGuardTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReaderSeed.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReadPlanTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionClearTextTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionConcurrencyTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionDiffTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionPartitionTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionPathTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionPrivilegesTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionRecordTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionScopeTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionTriggerTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReservedRecordTriggerTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/SchemaApplyTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ScopeReadTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/SnapshotReadTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/SubjectTypeReadTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/TransactionWriteTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/WindowTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/WriterPartitionTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/WriterReservedRecordTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 5, Q1 ruling (no wall-clock month anywhere in tests), design C8, D6–D9.
  - Steps:
    - `internal static class TestClock`: `Base = new DateTimeOffset(2025, 3, 15, 12, 0, 0, TimeSpan.Zero)`, `MidMonth(int months = 0) => Base.AddMonths(months)`, `MonthStart(int months = 0)` = first day 00:00 UTC of that month.
    - `ReaderSeed.MidMonth` → `TestClock.MidMonth` (`RedactionSql.At` follows). Static `Now` fields in `WriterPartitionTests`, `TransactionWriteTests`, `EnlistedWriteTests`, `NulRejectionTests`, `WriterReservedRecordTests` → `TestClock.MidMonth()`.
    - `AuditDatabase.CreateAsync`: add `int? fixedMonths = 1` creating partitions for `TestClock.MonthStart(0..n)` with `CREATE TABLE {schema}.{prefix}_{yyyy_MM} PARTITION OF {table} FOR VALUES FROM ('{start:O}') TO ('{end:O}')` (same name and bound form as `<prefix>_create_partitions`). Order: Scripts → fixed partitions → ImmutabilityScripts → privileges. `monthsAhead` (helper, DB clock) default → `null`. Callers that pass `monthsAhead: n` to place rows switch to `fixedMonths: n`.
    - Helper-semantics tests (`PartitionFunctionTests`, `RedactionPartitionTests`, `ReservedRecordTriggerTests`): pass `fixedMonths: null`, keep the helper, read the month in the helper's statement: `SELECT {create_partitions}(n), date_trunc('month', now() AT TIME ZONE 'UTC')`, place rows relative to it (D9).
    - Any writer that writes rows uses `FixedTimeProvider`; DI-resolved writers get `FixedTimeProvider` registered in the container.
  - Acceptance:
    - `rg -n "UtcNow|DateTime\.Now|TimeProvider\.System" tests/Pernix.AuditTrail.PostgreSql.Integration.Tests` returns only: `FixedTimeProvider` members, guard tests whose writer never writes, `RegistrationTests` asserting the default registration, `RedactionConcurrencyTests` elapsed-time deadline. List the hits in the commit body.
    - Whole PostgreSql test project green. Test intent unchanged (Req 5 AC4): row routing by month, uncovered month throws `AuditPartitionMissingException` and rolls back.

- [ ] 4 Fixed test clock: EF Core integration tests
  - Deps: 1
  - Files: tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/TestClock.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/AppendExtensionTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/AuditDatabase.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/BypassedCommitTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/DiscardLogTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/ExecutionStrategyTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/FailureTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/FixedTimeProvider.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/GuardTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/PoolingTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/QueueCommitTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/RecordingWriter.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/RegistrationTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/RollbackTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/SavepointTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/ThrowingWriter.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 5, Q1 ruling, design C8, D6, D8.
  - Steps:
    - `internal static class TestClock` identical in content to task 3's (namespace `Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests`): `Base` 2025-03-15T12:00Z, `MidMonth`, `MonthStart`.
    - `AuditDatabase.CreateAsync`: replace `create_partitions(1)` with fixed partitions for `TestClock.MonthStart(0..1)` (`CREATE TABLE {schema}.{prefix}_{yyyy_MM} PARTITION OF … FOR VALUES FROM … TO …`). `Writer(TimeProvider? timeProvider = null)` default → `new FixedTimeProvider(TestClock.MidMonth())`.
    - `QueueCommitTests` (`Rows_of_one_commit_share_created_at`): `TestClock.MidMonth()` instead of `DateTimeOffset.UtcNow`.
    - DI-registered writers that write rows: register `FixedTimeProvider(TestClock.MidMonth())`.
  - Acceptance:
    - `rg -n "UtcNow|DateTime\.Now|TimeProvider\.System" tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests` returns only `FixedTimeProvider` members and tests asserting the default registration. List hits in commit body.
    - Whole EF test project green.

- [ ] 5 Cursor table-text binding: pinning test and XML sentence
  - Deps: 3
  - Files: src/Pernix.AuditTrail.PostgreSql/PostgreSqlAuditTrailReader.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/CursorRejectionTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 6 AC6, design C10, D13.
  - Steps:
    - Test in `CursorRejectionTests`: database with unqualified table (`AuditDatabase.CreateAsync(..., qualified: false)` or explicit), page 1 from reader on `AuditTable.Parse("<table>")`, its cursor passed to reader on `AuditTable.Parse("<schema>.<table>")` → `AuditInvalidCursorException`. Use `TestClock` dates.
    - IF the test shows the cursor is accepted THEN stop and orca orchestration ask (docs would contradict code, Req 9 AC2).
    - `PostgreSqlAuditTrailReader` class `<remarks>`, after "A cursor is bound to this reader's table, read, filters, window and direction.": add `The table is compared as written, so a cursor issued for <c>audit</c> is rejected with <see cref="AuditInvalidCursorException"/> by a reader for <c>public.audit</c>.` No other src change.
  - Acceptance:
    - New test green, whole PostgreSql test project green, build clean.
    - Commit message carries [comment-verbosity-ok] only if the hook flags the XML line (public-API XML doc).

- [ ] 6 Floor project: PostgreSql on postgres:13.23 with Npgsql 8.0.3
  - Deps: 1, 3, 5
  - Files: tests/Pernix.AuditTrail.PostgreSql.Floor.Integration.Tests/Pernix.AuditTrail.PostgreSql.Floor.Integration.Tests.csproj, tests/Pernix.AuditTrail.PostgreSql.Floor.Integration.Tests/PostgreSqlFixture.cs, AuditTrail.slnx, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/AuditCursorTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/AuditDatabase.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/AuditTableTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/CommittedScriptsTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/CursorRejectionTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/EnlistedWriteTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ExactSubjectReadTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/FilterTextTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/FixedTimeProvider.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ImmutabilityTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/NulGuardAllocationTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/NulGuardTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/NulRejectionTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/PagingTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/PartitionFunctionTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/PrefixReadTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/PrivilegesTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/QueryHashTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReaderConstructionTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReaderGuardTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReaderRegistrationTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReaderSeed.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReaderSqlTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReadPlanTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionClearTextTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionConcurrencyTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionDiffTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionPartitionTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionPathTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionPrivilegesScriptTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionPrivilegesTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionRecordTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionScopeTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionTriggerTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RegistrationTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RepoFiles.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReservedRecordGuardAllocationTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReservedRecordGuardTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReservedRecordTriggerTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/SchemaApplyTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/SchemaScriptsTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ScopeReadTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/SnapshotReadTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/SubjectIdRangeTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/SubjectTypeReadTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/TestClock.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/TestContainer.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/TransactionWriteTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/WindowTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/WriterPartitionTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/WriterReservedRecordTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 3, Q3 ruling, design C6, D4, D5, D10, R2. Shared test files are in Files only for R2 edits (Npgsql 8 API).
  - Steps:
    - csproj (shape of ~/sources/pernix-outbox-relay/client/tests/Pernix.OutboxRelay.Client.EntityFrameworkCore.Floor.Integration.Tests): `net10.0`, `OutputType Exe`, `RootNamespace Pernix.AuditTrail.PostgreSql.Integration.Tests`, `CentralPackageTransitivePinningEnabled=false`. `Npgsql` `VersionOverride="8.0.3"`, `Microsoft.Extensions.DependencyInjection.Abstractions` `VersionOverride="8.0.0"`, other test packages as the main project (central versions). `<Compile Include="..\Pernix.AuditTrail.PostgreSql.Integration.Tests\**\*.cs" Exclude="…\PostgreSqlFixture.cs;…\obj\**;…\bin\**" LinkBase="Shared" />`. Project reference src/Pernix.AuditTrail.PostgreSql.
    - Own `PostgreSqlFixture.cs`: copy of main fixture, `Image = "postgres:13.23"`.
    - Add project to `AuditTrail.slnx` under `/tests/`.
    - R2: Npgsql 10-only call in a shared file → rewrite to API present in 8.0.3 (test-only), main project stays green.
    - D10: exclude a linked file only for test-only version differences (PG 17 plan shape, exact server text, no 8.x API). One `Exclude` entry each with one-line XML comment naming the reason.
    - Package behaviour difference, or high NuGet advisory on a floor → orca orchestration ask (Req 3 AC8, Req 9). No SQL edit.
  - Acceptance:
    - `dotnet restore` shows Npgsql 8.0.3 and DI Abstractions 8.0.0 resolved for the floor project (`dotnet list tests/Pernix.AuditTrail.PostgreSql.Floor.Integration.Tests package --include-transitive`).
    - Floor project green on postgres:13.23; main PostgreSql project green on 17.11.
    - Req 3 AC2 coverage present (writer four append members, partition-missing, every read kind, paging, schema apply V001–V003 + immutability V001–V002, both privileges scripts, redaction trigger installed and absent). Exclusion list in commit body.
    - No .github/ change.

- [ ] 7 Floor project: EF Core 8.0.10 on postgres:13.23
  - Deps: 1, 4, 6
  - Files: tests/Pernix.AuditTrail.EntityFrameworkCore.Floor.Integration.Tests/Pernix.AuditTrail.EntityFrameworkCore.Floor.Integration.Tests.csproj, tests/Pernix.AuditTrail.EntityFrameworkCore.Floor.Integration.Tests/PostgreSqlFixture.cs, AuditTrail.slnx, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/AppendExtensionTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/AuditDatabase.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/AuditQueueErrorsTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/BypassedCommitTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/CapturingLoggerProvider.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/CommandCountingInterceptor.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/DiscardLogTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/EfBehaviourPinTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/EfUnitOfWorkShape.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/EventRecorder.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/ExecutionStrategyTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/FailureTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/FixedTimeProvider.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/GuardTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/Item.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/ItemsDbContext.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/PoolingTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/QueueCommitTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/RecordingWriter.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/RegistrationTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/RollbackTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/SavepointTests.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/TestClock.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/TestContainer.cs, tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests/ThrowingWriter.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 3, Q2/Q3 rulings, design C6, D4, D5, D10, D12. Shared test files in Files only for EF 8 API edits.
  - Steps:
    - csproj as task 6 over EF test sources: `RootNamespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests`, `CentralPackageTransitivePinningEnabled=false`, `Microsoft.EntityFrameworkCore.Relational` `VersionOverride="8.0.10"`, `Npgsql.EntityFrameworkCore.PostgreSQL` `VersionOverride="8.0.10"`, `Npgsql` `VersionOverride="8.0.5"`. Linked `..\Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests\**\*.cs` except `PostgreSqlFixture.cs`, obj, bin. References src/Pernix.AuditTrail.EntityFrameworkCore and src/Pernix.AuditTrail.PostgreSql.
    - Own `PostgreSqlFixture.cs` copy with `postgres:13.23`.
    - Add to `AuditTrail.slnx` under `/tests/`.
    - EF 10-only test API in shared file → rewrite to EF 8.0 API (test-only), main EF project stays green. Exclusions per D10 with reason comment.
    - Package behaviour difference or high advisory → orca orchestration ask.
  - Acceptance:
    - Resolved versions EF Relational 8.0.10, Npgsql.EntityFrameworkCore.PostgreSQL 8.0.10, Npgsql 8.0.5 (`dotnet list … package --include-transitive`).
    - Floor EF project green on postgres:13.23; main EF project green. Exclusion list in commit body. No .github/ change.

- [ ] 8 Benchmark host, PostgreSQL provider, write suite
  - Files: benchmarks/Pernix.AuditTrail.Benchmarks/Pernix.AuditTrail.Benchmarks.csproj, benchmarks/Pernix.AuditTrail.Benchmarks/Program.cs, benchmarks/Pernix.AuditTrail.Benchmarks/Infrastructure/BenchPostgres.cs, benchmarks/Pernix.AuditTrail.Benchmarks/Suites/WriteBenchmarks.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 1 AC1–AC4, AC10, Req 2 AC2, design C1, C2, D1, D2.
  - Steps:
    - csproj: add `Npgsql`, `Testcontainers.PostgreSql` (central versions, no props change). Stays out of release units.
    - `BenchPostgres` (adapt pattern of ~/sources/pernix-outbox-relay/benchmarks/Pernix.OutboxRelay.Benchmarks Program.cs `PgEnvironment`, copy never reference): `ConnectionVariable = "AUDITTRAIL_BENCH_CONNECTION"`; unset + Docker → host starts `postgres:17.11` as user `postgres` with 2-minute bounded start, exports the variable to BDN child processes, disposes at exit; unset + no Docker → fail naming both options. `Describe()` = server version.
    - Program.cs: print run header once (commit `git rev-parse --short HEAD`, CPU, cores, RAM, OS, arch, runtime, GC mode, PostgreSQL version), then BenchmarkSwitcher as today.
    - `WriteBenchmarks`: `[MemoryDiagnoser]`; GlobalSetup schema `bench_<guid>` via `AuditTrailSchema.Scripts` + `<prefix>_create_partitions(1)`, one open connection; `[Params(256, 4096, 65536)] SnapshotBytes` (UTF-8 bytes of `after`, `before` same size one member changed), `[Params(1, 10)] Entries`, `[Params(true, false)] ReserveTrigger` (`false` → `DROP TRIGGER <prefix>_reserve_record ON <table>`, bench-only). Entries pre-built with `AuditSnapshot.FromUtf8`. `[Benchmark(Baseline = true)] EmptyTransaction` (begin + rollback); `[Benchmark] Append` (begin, `AppendAsync(transaction, entry)` or list, rollback).
  - Acceptance:
    - Build clean. `dotnet run -c Release --project benchmarks/Pernix.AuditTrail.Benchmarks -- --filter '*WriteBenchmarks*' --job dry` completes with Docker and with `AUDITTRAIL_BENCH_CONNECTION`.
    - No change outside benchmarks/.

- [ ] 9 Read benchmarks, dataset and plans verb
  - Deps: 8
  - Files: benchmarks/Pernix.AuditTrail.Benchmarks/Program.cs, benchmarks/Pernix.AuditTrail.Benchmarks/Infrastructure/ReadDataset.cs, benchmarks/Pernix.AuditTrail.Benchmarks/Suites/ReadBenchmarks.cs, benchmarks/Pernix.AuditTrail.Benchmarks/Plans.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 1 AC5–AC7, AC9, AC10, design C3, D3, Data Models "Read benchmark dataset".
  - Steps:
    - `ReadDataset.EnsureAsync(rows)`: schema `bench_read_<rows>` reused when row count matches; else `Scripts`, `<prefix>_create_partitions(11)`, one `INSERT … SELECT … FROM generate_series(1, rows)` per design Data Models (subject_type `order` 90% / `customer` 10%, subject_id `t<g % 100>/o<g>`, scope NULL when `g % 10 = 0` else `s<g % 50>`, ~512 B `after`, `before` NULL, `created_at` spread over 12 months from DB `date_trunc('month', now())`), `ANALYZE`.
    - `ReadBenchmarks`: `[MemoryDiagnoser]`, `[Params(100_000, 1_000_000)] Rows`, window 12 months, page 50, `NewestFirst`. `PrefixFirstPage` (`BySubjectIdPrefixAsync` `order`, `t7`, `/`), `PrefixNextPage` (cursor of page 1), `UnscopedFirstPage` (`ByScopesAsync` `["s1"]`, `includeUnscoped: true`), `ScopedFirstPage` (`includeUnscoped: false`).
    - `plans` verb in Program.cs → `Plans.RunAsync`: per case and size, session `LOAD 'auto_explain'` with `log_min_duration = 0`, `log_analyze`, `log_buffers`, `log_nested_statements`, `log_level = notice`; call the public reader; capture Npgsql `Notice`; print markdown: plan, rows removed by filter, shared hit/read. `LOAD` denied → fail naming superuser need.
    - No index, no reader visibility change (G6, NG2).
  - Acceptance:
    - `--filter '*ReadBenchmarks*' --job dry` and `-- plans` complete locally.

- [ ] 10 Diff benchmarks
  - Files: benchmarks/Pernix.AuditTrail.Benchmarks/Infrastructure/Documents.cs, benchmarks/Pernix.AuditTrail.Benchmarks/Suites/DiffBenchmarks.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 1 AC8, AC11, design C4, Data Models "Diff document", NG9.
  - Steps:
    - `Documents`: deterministic generator (fixed seed), target byte size ±128 B (idea of tests/Pernix.AuditTrail.Unit.Tests/AllocationTests.cs, copied). Shapes `Flat`, `Nested` (3 levels), `KeyedArray` (`/items` objects with `id`), `UnkeyedArray`. Changes `Equal` (members reordered), `One` (one leaf), `Ten` (10% of leaves).
    - `DiffBenchmarks`: `[MemoryDiagnoser]`, `[Params] Shape`, `[Params(1024, 102400)] Bytes`, `[Params] Change`. Options: `AuditDiffOptions.CreateBuilder().KeyArray("/items", "id")` for `KeyedArray`, `AuditDiffOptions.None` otherwise. `[Benchmark] CompareUtf8`, `[Benchmark] AreSameUtf8`.
    - No unit test change.
  - Acceptance:
    - `--filter '*DiffBenchmarks*' --job dry` completes, no database needed.

- [ ] 11 Run benchmarks and write BENCHMARKS.md
  - Deps: 8, 9, 10
  - Files: BENCHMARKS.md
  - Verify: BENCHMARKS.md has every section of design C5, environment block per Req 2 AC2, median and spread of 3 runs per table, rerun command per suite; unscoped finding rule of design C3 evaluated and stated either way
  - Purpose: Req 1 AC9, Req 2, design C3 finding rule, C5, D1, D2, R4.
  - Steps:
    - Idle machine, Release. Run each suite 3 times (default job) and `plans` once. Record medians and spread (max − min).
    - Structure as ~/sources/pernix-outbox-relay/BENCHMARKS.md (copy structure, own text): intro (commit, date), what is measured and why (direction point 9, Principle 4, allocated bytes as metric, time as context, trigger cost is server time D1, write rolls back D2), suite table (`Suite | Measures | Unit | Needs`), results (write per size × entries, trigger delta, reads per size with plan shape, diff per shape × size × change), environment, method (commands, prerequisites incl. `auto_explain` superuser), history (one row).
    - Unscoped finding: IF `UnscopedFirstPage` mean at 1M ÷ 100k > 15 OR plan at 1M shows `Rows Removed by Filter` > 5000 on the `scope IS NULL` branch THEN section "Unscoped branch" with numbers, plan excerpt, "candidate: partial index on `(created_at, id) WHERE scope IS NULL`, additive script, Architect decision", and say so in worker_done body. Never add an index.
  - Acceptance:
    - No file other than BENCHMARKS.md changed.

- [ ] 12 Docs: redaction and partitions
  - Files: docs/redaction.md, docs/partitions.md
  - Isolation: worktree
  - Verify: every claim checked against src/Pernix.AuditTrail.PostgreSql (AuditTrailSchema.cs XML docs, Sql/**) and docs/specs/2026-12-09-redaction; every code sample uses existing public API and script names
  - Purpose: Req 7 AC1, AC2, AC7, AC8, design C9.
  - Steps:
    - docs/redaction.md: calling `<prefix>_redact` (all arguments, `clear_text` required, `created_at` app clock or explicit `now()`), definer (NOLOGIN) / caller (EXECUTE only) / app role model and `AuditTrailSchema.RedactionPrivilegesScript(table, appRole, definerRole, callerRole, namePrefix)`, script order (mandatory V003 before immutability V002), `"$redacted:<n>"` marker and caveats (equality visible within one subject, literal string indistinguishable), collapse of redacted objects/arrays to one change at their path, typed reads (deserializing a marker into a non-string member throws `JsonException`; read raw `AuditRecord.After` or use tolerant types), erase a person = one call per subject found via `IAuditTrailReader` (calls may share one transaction), record rows (reserved shape, never redacted, `paths` and `comment` hold no personal data, use `*`), rows committed after the redaction snapshot not redacted, `subject_id`/`actor_id`/`on_behalf_of` opaque.
    - docs/partitions.md: `<prefix>_create_partitions(months_ahead)` (0–120, DB clock), `<prefix>_partition_headroom()` with alert recipe (scheduled query, alert below N months, job runs helper), `AuditPartitionMissingException` (business write rolls back), app vs DB clock at month boundary (keep N ≥ 1), `MINVALUE`/`MAXVALUE`-bounded partition not counted by `<prefix>_month_covered`, retention = `DETACH PARTITION` then `DROP TABLE` by adopter tooling, not blocked by immutability scripts.
    - Plain sentences, tables for contracts, no relay links.
  - Acceptance:
    - Content mismatching code → orca orchestration ask (Req 9 AC2), no code change.

- [ ] 13 Docs: migrations, SIEM recipe, EF Core
  - Files: docs/migrations.md, docs/siem.md, docs/efcore.md
  - Isolation: worktree
  - Verify: every code sample uses existing public API (AuditTrailSchema, PostgreSqlAuditTrailWriter, EF extension names in src/Pernix.AuditTrail.EntityFrameworkCore); EF gap list matches pernix-architecture ADR 0001 point 4 clarification and 2026-12-09 amendment
  - Purpose: Req 7 AC4–AC8, design C9, D12.
  - Steps:
    - docs/migrations.md: EF Core migrations (one migration per script, `migrationBuilder.Sql(script.Sql)` from `AuditTrailSchema.Scripts`/`ImmutabilityScripts`, privileges scripts), DbUp (scripts from accessors in `Version` order), Flyway (committed `Vnnn__name.sql` rendered for the adopter table), plus sample xUnit test comparing committed files to accessor output byte for byte (ADR 0001 point 5), and a `.gitattributes` `*.sql text eol=lf` note.
    - docs/siem.md: one transaction holds the audit append and the `pernix-outbox-relay` publish; documented composition only, no package dependency between blocks; may link the relay repo.
    - docs/efcore.md: bypassed-commit residual gaps with exact cases (`GetDbTransaction().Commit()`, raw SQL `COMMIT`, `ExecuteUpdate`/`ExecuteDelete` outside an EF transaction, detection at next `SaveChanges`/enqueue/`…Async(DbContext, …)`/`Commit[Async]`, disposed transaction → Warning only, older named savepoint keeps later rows, rebind after raw commit undetected), citing `pernix-architecture` ADR 0001 point 4 clarification and 2026-12-09 amendment. State: EF package has no Npgsql dependency; Npgsql 8.0.5 is only the floor test provider (D12).
  - Acceptance:
    - Content mismatching code → orca orchestration ask, no code change.

- [ ] 14 Docs: reads
  - Deps: 5, 11
  - Files: docs/reads.md
  - Isolation: worktree
  - Verify: claims match PostgreSqlAuditTrailReader XML docs and docs/specs/2026-12-08-postgresql-query/design.md; cost figures cite BENCHMARKS.md
  - Purpose: Req 7 AC3, design C9.
  - Steps:
    - Read kinds (`BySubjectAsync`, `BySubjectTypeAsync`, `BySubjectIdPrefixAsync`, `ByScopesAsync`), keyset paging and opaque cursor, no count, order by app clock `created_at` then `id`, not commit order (late committer before cursor not returned), cursor bound to table text as written (`audit` vs `public.audit` rejected), prefix read top-N sort over all matches in window (narrow window advice), unscoped branch cost grows with window, numbers and finding (if any) from BENCHMARKS.md.
  - Acceptance:
    - Content mismatching code → orca orchestration ask.

- [ ] 15 README
  - Deps: 6, 7, 11, 12, 13, 14
  - Files: README.md
  - Isolation: worktree
  - Verify: README follows design C9 structure; every link resolves; tested-versions table matches tasks 6–7 floor projects and central versions; guarantees text matches Req 6 AC1–AC4
  - Purpose: Req 2 AC6, Req 3 AC7, Req 6 AC1–AC5, Req 7 AC9, design C9, D12.
  - Steps:
    - Structure of ~/sources/pernix-outbox-relay/README.md (own text): tagline, badges (keep existing), at a glance, contents, why, packages & installation (package table + tested-versions table from design C9), quick start (create table via `AuditTrailSchema.Scripts`, privileges, register, append in a transaction, read a page), how it works, guarantees (append-only for app role, not tamper-evident against owner/superuser, privileges are the guarantee, immutability optional, `DETACH`/`DROP` partitions sanctioned and not blocked, opaque `subject_id`/`actor_id`/`on_behalf_of`, non-goals: tamper evidence, retention scheduling, SIEM shipping, automatic change capture), performance (link BENCHMARKS.md), documentation (link every docs/*.md and docs/adr/), development, license.
    - Remove "in development" status line only if every package is implemented (true); no release claim (no tag yet).
  - Acceptance:
    - No file other than README.md changed.

- [ ] 16 Final verification
  - Deps: 2, 3, 4, 5, 6, 7, 11, 15
  - Files: docs/specs/2026-12-09-bench-docs/verification.md
  - Verify: verification.md records each check below with command and result
  - Purpose: G1–G6, design Testing Strategy.
  - Steps:
    - `dotnet build AuditTrail.slnx -c Release` clean; `dotnet test` for all five test projects green (floor on postgres:13.23).
    - `git diff --stat main...HEAD -- src` shows only `src/Pernix.AuditTrail.PostgreSql/PostgreSqlAuditTrailReader.cs` (G6). No change in `.github/`, `Directory.Packages.props`, `docs/schema/`, `src/**/Sql/`.
    - `rg -n "UtcNow|DateTime\.Now|TimeProvider\.System" tests` hits only the allowed list (tasks 3–4).
    - `git add --renormalize . && git status --porcelain` empty.
    - Floor exclusions (tasks 6–7) and unscoped finding (task 11) listed for the PR description.
  - Acceptance:
    - Any failure → orca orchestration send escalation naming the task to reopen; no fix in this task.
