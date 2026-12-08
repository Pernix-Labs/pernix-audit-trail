---
status: approved
createdAt: 2026-12-08T21:10:35Z
updatedAt: 2026-12-08T21:41:06Z
approvedAt: 2026-12-08T21:12:49Z
completedAt: 2026-12-08T21:41:06Z
---

# Tasks: PostgreSQL writer and schema scripts (Pernix.AuditTrail.PostgreSql, write side)

**Spec ID:** 2026-12-08-postgresql-writer
**Requirements:** [requirements.md](./requirements.md)
**Design:** [design.md](./design.md)

<!--
Common rules for every task (each block repeats the ones it needs):
- Spec refs: docs/specs/2026-12-08-postgresql-writer/requirements.md (Req N ACm), design.md (sections by component name, D1–D13, F1–F7).
- src/Pernix.AuditTrail.PostgreSql: net8.0, TreatWarningsAsErrors, nullable, XML docs on every public member. Namespace Pernix.AuditTrail.PostgreSql. One public type per file. Helpers `internal`.
- Refs: core, Npgsql 8.0.3 floor, DI abstractions 8.0.0 floor. No new PackageReference anywhere (src or tests). No LINQ, no reflection in src.
- Messages name parameter/column/index/offset, never field values or snapshot content.
- Outbox pattern sources (copy, never reference): ~/sources/pernix-outbox-relay/client/src/Pernix.OutboxRelay.Client.PostgreSql/, ~/sources/pernix-outbox-relay/client/src/Pernix.OutboxRelay.Client/OutboxTable.cs, ~/sources/pernix-outbox-relay/client/tests/Pernix.OutboxRelay.Client.Docs.Unit.Tests/.
- Tests: tests/Pernix.AuditTrail.PostgreSql.Integration.Tests (net10.0, xunit v3, postgres:17.11 assembly fixture PostgreSqlFixture). Unit and integration tests share this project (D9). Run: dotnet test --project tests/Pernix.AuditTrail.PostgreSql.Integration.Tests (Docker required).
- Comment-verbosity hook: commit with [comment-verbosity-ok] only when extra comment lines are XML docs on public API (plus spec-required notes). Other overflow: trim, never override.
- Commit only declared Files. No edits outside them.
-->

- [ ] 1 Identifier, AuditTable, scaffold removal
  - Files: src/Pernix.AuditTrail.PostgreSql/Pernix.AuditTrail.PostgreSql.csproj, src/Pernix.AuditTrail.PostgreSql/Identifier.cs, src/Pernix.AuditTrail.PostgreSql/AuditTable.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ScaffoldTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/AuditTableTests.cs
  - Verify: standard
  - Purpose: validated table type (Req 1 AC1–2), design.md "AuditTable", "Identifier", D1.
  - Steps:
    - csproj: add `<IsAotCompatible>true</IsAotCompatible>` (NFR: AOT/trim analyzers clean; core csproj has same). Add `<EmbeddedResource Include="Sql\**\*.sql" LogicalName="Pernix.AuditTrail.PostgreSql.Sql.%(RecursiveDir)%(Filename)%(Extension)" />` shaped so logical names become `…Sql.Mandatory.V001__x.sql`, `…Sql.Immutability.V001__x.sql`, `…Sql.Privileges.grant_app_role.sql` (RecursiveDir has `/` or `\`: if MSBuild keeps the separator, use three explicit items, one per folder). No other change.
    - `internal static class Identifier`: `IsValidPart(ReadOnlySpan<char>)` (`[A-Za-z_][A-Za-z0-9_]*`, ≤ 63), `IsReserved(string)`, keyword `FrozenSet<string>` (OrdinalIgnoreCase), R/T reserved set copied from outbox `OutboxTable`.
    - `public readonly struct AuditTable`: `static Parse(string text)`, `string? Schema`, `string Name` (empty on default), `ToString()` (empty on default). Copy `OutboxTable` verbatim except names/messages; identifier logic delegates to `Identifier`. Errors `ArgumentException(paramName: "text")`.
    - Delete `ScaffoldTests.cs`. Add `AuditTableTests.cs`: valid `name`, `schema.name`; null, empty, bad grammar each part, 63 ok / 64 throws, reserved keyword (case-insensitive), 3 parts, default struct `Name`/`ToString` empty.
  - Acceptance: `dotnet build AuditTrail.slnx` clean; `AuditTableTests` green.

- [ ] 2 NulGuard, AuditColumns, NUL exception
  - Files: src/Pernix.AuditTrail.PostgreSql/AuditColumns.cs, src/Pernix.AuditTrail.PostgreSql/NulGuard.cs, src/Pernix.AuditTrail.PostgreSql/AuditNulCharacterException.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/NulGuardTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/NulGuardAllocationTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 5 guard, zero allocation on pass; design.md "NulGuard", "AuditNulCharacterException", D4, D5.
  - Steps:
    - `internal static class AuditColumns`: `const string` per column (`subject_type`, `subject_id`, `action`, `actor_id`, `actor_type`, `on_behalf_of`, `scope`, `correlation_id`, `source`, `state_schema`, `description`, `comment`, `before`, `after`, `created_at`) in Req 4 AC1 order. Writer (task 5) builds INSERT from these.
    - `public sealed class AuditNulCharacterException : ArgumentException`: props `string Column`, `int Index` (-1 single-entry), `int Offset`. `ParamName` `entry` or `entries`. Messages exactly per design.md: string `Column 'subject_id' of entries[3] contains U+0000 at char offset 5. PostgreSQL text and jsonb cannot store it.`; snapshot `… at byte offset 41 (escape \u0000) …`. Single-entry form names `entry` without index. Never values. XML docs.
    - `internal static class NulGuard.Check(AuditEntry entry, string paramName, int index)`: string fields in Req 4 AC1 order via `AsSpan().IndexOf('\0')` (null optional = skip); then `before`, `after` forward scan per design.md pseudocode (skip escape pair). First hit throws.
  - Acceptance:
    - NulGuardTests: `\u0000` in string value and in member name rejected (byte offset correct); `\\u0000` accepted; `\\\u0000` rejected; NUL in each of the string columns (incl. optional) rejected with column + char offset; index in list form, -1 single; message excludes value/content; absent snapshot ok.
    - NulGuardAllocationTests: non-parallel collection (`DisableParallelization = true`), warm-up, `GC.GetAllocatedBytesForCurrentThread` delta == 0 on passing entry with ~1 KB and ~100 KB snapshots (core `AllocationTests` pattern, tests/Pernix.AuditTrail.Unit.Tests/AllocationTests.cs).

- [ ] 3 Schema scripts, SQL templates, partition functions
  - Deps: 1
  - Files: src/Pernix.AuditTrail.PostgreSql/AuditSchemaScript.cs, src/Pernix.AuditTrail.PostgreSql/AuditTrailSchema.cs, src/Pernix.AuditTrail.PostgreSql/SqlTemplates.cs, src/Pernix.AuditTrail.PostgreSql/Sql/Mandatory/V001__create_audit_trail.sql, src/Pernix.AuditTrail.PostgreSql/Sql/Mandatory/V002__partition_functions.sql, src/Pernix.AuditTrail.PostgreSql/Sql/Immutability/V001__reject_changes.sql, src/Pernix.AuditTrail.PostgreSql/Sql/Privileges/grant_app_role.sql, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/AuditDatabase.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/SchemaScriptsTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/SchemaApplyTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/PartitionFunctionTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 7, Req 8 AC1–4/AC8, script text of Req 9 and Req 10; design.md "AuditSchemaScript", "AuditTrailSchema", "SqlTemplates", "Data Models" (all four scripts), D2, D6, D7, D8, D10, F3, F4.
  - Steps:
    - SQL files exactly per design.md "Data Models", tokens `audit_schema.`, `audit_trail_`, `audit_trail`, `audit_app_role`. V002: three functions with `SET TimeZone = 'UTC'`, `SECURITY INVOKER`, no `search_path` pin; `create_partitions` steps 1–5 incl. `LOCK TABLE … SHARE UPDATE EXCLUSIVE`, range 0..120 → `invalid_parameter_value`, copy `<prefix>_no_truncate` trigger to each new partition when parent has it. Immutability V001: `<prefix>_reject_change()` (name/signature fixed, D8), row + statement triggers, DO block adding truncate trigger to existing partitions lacking it. Privileges: per design.md (catalog-resolved schema, `REVOKE ALL` first).
    - `public sealed record AuditSchemaScript(int Version, string Name, string Sql)`.
    - `internal static class SqlTemplates`: copy outbox `PostgreSqlOutboxSchema` loading (embedded resources by logical prefix, `Vnnn__name.sql` regex for Mandatory/Immutability, `--` comment strip, trim, `InvalidOperationException` on bad name or empty set); one-pass regex render of the 4 tokens; static `LongestSuffix` = max identifier run after `audit_trail_` across all templates, ≥ 8 (expected 19 → max prefix 44).
    - `public static class AuditTrailSchema`: `Version` (2), `ImmutabilityVersion` (1), `Scripts`, `ImmutabilityScripts`, `PrivilegesScript` per design.md signatures and validation (default table, prefix default `table.Name`, prefix grammar/length, `appRole` null/grammar/≤63/R-T keyword/`public`). New array per call. XML docs: missing-partition outage risk + headroom function (Req 8 AC8), helper needs table owner, run ahead off-peak with `lock_timeout`, DB `now()` vs app clock skew absorbed by N ≥ 1, integrity statement (append-only for app role, not tamper-evident vs owner/superuser), role folds to lower case, `ImmutabilityScripts`: DETACH/DROP not blocked (D10), partitions created outside the helper lack truncate trigger until DO block rerun.
    - `AuditDatabase.cs` (test helper, reused by later tasks): creates unique schema per test class on `PostgreSqlFixture.ConnectionString`, applies `Scripts` (and optionally `ImmutabilityScripts`, `PrivilegesScript`) only via `AuditTrailSchema`, calls `<prefix>_create_partitions(n)`, exposes `AuditTable`, prefix, open-connection factory. Keep small.
  - Acceptance:
    - SchemaScriptsTests (no container): order `V001`,`V002`, `Vnnn__name`, new list per call, prefix default, 44 ok / 45 throws `namePrefix`, bad prefix grammar, default table, role null / bad / keyword / `public` (any case) throw `appRole`, `Version` 2, `ImmutabilityVersion` 1, no unrendered `audit_trail`/`audit_schema`/`audit_app_role` after render with distinct table/prefix, no `--` inside literals in templates, every template name matches regex.
    - SchemaApplyTests: catalog asserts partitioned `RANGE (created_at)`, PK `(created_at, id)`, column types/nullability, `COLLATE "C"` on `subject_type`/`subject_id`, `id` default `nextval` of `<prefix>_id_seq`, three indexes with exact columns, all sequence/index/constraint/function names start with prefix (Req 7 AC5–7). Both `name` and `schema.name` table forms.
    - PartitionFunctionTests (SQL only, no writer): helper creates current UTC month + N named `<prefix>_yyyy_MM` with exact bounds; rerun same / smaller N returns 0 and leaves partitions unchanged; adopter-made multi-month partition counted; headroom 0 before, N after; headroom changes nothing; N = -1 / 121 / NULL → `22023`; session `TimeZone` non-UTC still correct (F4); no default partition exists.
    - `dotnet build AuditTrail.slnx` clean.

- [ ] 4 Immutability and privileges integration tests
  - Deps: 3
  - Files: tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ImmutabilityTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/PrivilegesTests.cs, src/Pernix.AuditTrail.PostgreSql/Sql/Immutability/V001__reject_changes.sql, src/Pernix.AuditTrail.PostgreSql/Sql/Privileges/grant_app_role.sql, src/Pernix.AuditTrail.PostgreSql/Sql/Mandatory/V002__partition_functions.sql
  - Isolation: worktree
  - Verify: standard
  - Purpose: prove Req 9, Req 10, Req 8 AC7, Req 12 AC5 on real PostgreSQL. SQL files listed only to fix defects these tests expose; no design change.
  - Steps:
    - Use `AuditDatabase` (task 3). Rows inserted with raw parameterized `INSERT` (writer not required here); supply `created_at` inside a covered month.
    - ImmutabilityTests: install `ImmutabilityScripts`; UPDATE, DELETE, TRUNCATE on parent and on a partition → `PostgresException` `23001`, message starts `audit rows are append-only`, row count unchanged; partition created by helper after install also rejects TRUNCATE/UPDATE/DELETE; INSERT ok; `ALTER TABLE … DETACH PARTITION` then `DROP TABLE` succeed (D10, F6); existing partitions present before install get truncate trigger (DO block).
    - PrivilegesTests: create test role (unique name), apply `PrivilegesScript(table, role)`, `SET ROLE`: INSERT ok (sequence USAGE), SELECT ok; UPDATE/DELETE/TRUNCATE on parent and on partition → `42501` with no trigger installed; works for unqualified and `schema.name` tables; rerun of script idempotent.
  - Acceptance: both classes green; any SQL fix keeps design.md text shape and SchemaScriptsTests (task 3) green.

- [ ] 5 PostgreSqlAuditTrailWriter and missing-partition error
  - Deps: 1, 2, 3
  - Files: src/Pernix.AuditTrail.PostgreSql/PostgreSqlAuditTrailWriter.cs, src/Pernix.AuditTrail.PostgreSql/AuditPartitionMissingException.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/FixedTimeProvider.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/TransactionWriteTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 1, 2, 4, Req 8 AC5; design.md "PostgreSqlAuditTrailWriter", "AuditPartitionMissingException", write call sequence steps 1–8, D3, D11, F1, F2.
  - Steps:
    - `public sealed class PostgreSqlAuditTrailWriter : IAuditTrailWriter`: ctor `(AuditTable table, TimeProvider timeProvider)` (default table → `ArgumentException(nameof(table))`, null clock → `ArgumentNullException`), `AuditTable Table`. INSERT text built once from `AuditColumns`, 15 positional `$n`, no `RETURNING`, no explicit `Prepare()` (D11).
    - Copy from outbox `PostgreSqlOutboxPublisher`: `AsNpgsqlTransaction`, `ConnectionOf` (completed-transaction check), `AsEnlistedConnection` (type, `Transaction.Current`, `State`, in that order; message names the `DbTransaction` overload), `NpgsqlBatch` per list, typed `NpgsqlParameter<T>`, `DBNull` param for null.
    - Parameter table exactly per design.md (text, `Integer`, `Jsonb` as `NpgsqlParameter<ReadOnlyMemory<byte>>`, `TimestampTz` as `DateTime` Kind Utc from `GetUtcNow().UtcDateTime`).
    - Call sequence: null guards → type/state guards → empty list return → validate pass (null element `ArgumentException` naming `entries[i]`, `NulGuard.Check`) → `ct.ThrowIfCancellationRequested()` → clock once → build + execute → `catch (PostgresException e) when (IsMissingPartition(e))` (`23514`, `ConstraintName` null, `TableName` equals `Table.Name` OrdinalIgnoreCase) → `AuditPartitionMissingException`.
    - All four members implemented here (enlisted ones tested in task 6). XML: `<inheritdoc/>` + remarks (transaction ownership, write order, guards, exceptions, auto-prepare opt-in).
    - `public sealed class AuditPartitionMissingException : DbException`: `AuditTable Table`, inner = `PostgresException`, `IsTransient` false, message per design.md with actual prefix, no `created_at` value.
    - `FixedTimeProvider : TimeProvider` (~10 lines, settable `UtcNow`), reused by tasks 6, 7.
  - Acceptance (TransactionWriteTests, `AuditDatabase` from task 3): ctor guards (default table, null clock); single + list insert; list `id` ascending in list order and shared `created_at` = fake clock; empty list no DB call (e.g. closed-after-guard check or statement count); null transaction/entry/entries, null element names index; non-Npgsql `DbTransaction` → `InvalidOperationException` naming type; completed transaction (after commit, after rollback) → `InvalidOperationException`, no row; cancelled token → `OperationCanceledException`, no row; absent vs `null` snapshot distinct on read (`IS NULL` vs `jsonb 'null'`); every column round-trips; snapshot bytes stored equal (`before::text` semantic compare); failed audit insert rolls back business write in same transaction (Req 12 AC2); other provider errors propagate unwrapped. `dotnet build AuditTrail.slnx` clean.

- [ ] 6 Enlisted, NUL rejection, writer partition tests
  - Deps: 5
  - Files: tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/EnlistedWriteTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/NulRejectionTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/WriterPartitionTests.cs, src/Pernix.AuditTrail.PostgreSql/PostgreSqlAuditTrailWriter.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 3, Req 5 AC5, Req 8 AC5–6, Req 12 AC2–4. Writer file listed only to fix defects these tests expose.
  - Steps (use `AuditDatabase`, `FixedTimeProvider`):
    - EnlistedWriteTests: `TransactionScope(AsyncFlowOption.Enabled)` + connection opened inside scope (`Enlist=true`): single + list insert, commit persists, dispose without Complete rolls back audit + business rows; no scope → `InvalidOperationException` naming the `DbTransaction` overload; closed connection; non-Npgsql `DbConnection`; null args; empty list; cancellation.
    - NulRejectionTests: list where entry k has `\u0000` in a snapshot, then in a text column → `AuditNulCharacterException` with index k, zero rows of the list inserted, transaction still usable; `\\u0000` snapshot inserts.
    - WriterPartitionTests: rows with fake clock in two covered months land in matching partitions (`tableoid::regclass`); fake clock in uncovered month → `AuditPartitionMissingException`, `InnerException` is `PostgresException` `23514`, `Table` set, message has no timestamp, business write in same transaction does not commit (both `DbTransaction` and `TransactionScope` paths); adopter CHECK-constraint violation (test adds named CHECK) propagates as raw `PostgresException`.
  - Acceptance: three classes green.

- [ ] 7 DI registration
  - Deps: 5
  - Files: src/Pernix.AuditTrail.PostgreSql/PostgreSqlAuditTrailServiceCollectionExtensions.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RegistrationTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 6; design.md "PostgreSqlAuditTrailServiceCollectionExtensions", D12.
  - Steps:
    - `AddPostgreSqlAuditTrailWriter(this IServiceCollection services, string table)` and `AddKeyedPostgreSqlAuditTrailWriter(this IServiceCollection services, object key, string table)`. Null `services`/`key` → `ArgumentNullException`. `AuditTable.Parse(table)` at call. Both: `services.TryAddSingleton(TimeProvider.System)`, then `AddSingleton<IAuditTrailWriter>(sp => new PostgreSqlAuditTrailWriter(parsed, sp.GetRequiredService<TimeProvider>()))` / `AddKeyedSingleton<IAuditTrailWriter>(key, (sp, _) => …)`. Abstractions-only APIs. Return `services`.
    - XML docs: clock ordering cases from design.md D12 (adopter before, `Add*` after, `TryAdd*` after, none).
  - Acceptance (RegistrationTests, no container, no DI container package: read `ServiceDescriptor`s and invoke factory with a stub `IServiceProvider`; if `ServiceCollection` is not reachable through the abstractions assembly, use a `List<ServiceDescriptor>`-backed `IServiceCollection` test double): singleton `IAuditTrailWriter` descriptor; keyed descriptor under key; invalid table throws `ArgumentException` at call; null key/services; empty collection → one `TimeProvider` descriptor, singleton, `TimeProvider.System`; adopter `TimeProvider` first → still only that descriptor; factory with stub `IServiceProvider` returning `FixedTimeProvider` → stub records the `TimeProvider` request, writer built with `Table` equal to parsed table (adopter clock used, no `TimeProvider.System` fallback in factory); both plain and keyed.

- [ ] 8 Committed rendered scripts and drift test
  - Deps: 3, 4
  - Files: docs/schema/postgresql/V001__create_audit_trail.sql, docs/schema/postgresql/V002__partition_functions.sql, docs/schema/postgresql/immutability/V001__reject_changes.sql, docs/schema/postgresql/privileges.sql, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RepoFiles.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/CommittedScriptsTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 11; design.md "Committed rendered scripts", outbox `FlywaySnippetTests` / `SchemaSnippets.CheckFlyway`.
  - Steps:
    - Render with reference table `audit.audit_trail`, default prefix, role `audit_app`; write the four files byte-exact (generate via a throwaway test run or small script; commit only the outputs).
    - `RepoFiles.cs`: locate repo root (walk up to `AuditTrail.slnx`), copied from outbox `RepoFiles.cs`.
    - `CommittedScriptsTests`: each package script (Scripts, ImmutabilityScripts, PrivilegesScript) equals its file byte for byte; failure message starts with the file's repo-relative path; pure check function testable with a flipped byte (fails naming file) and with a package script lacking a file (fails); committed file with no package script also fails.
  - Acceptance: tests green; flipped-byte and missing-file cases covered by tests, not by manual edit.

- [ ] 9 Package verification
  - Deps: 2, 4, 6, 7, 8
  - Verify: standard
  - Purpose: whole-spec gate G1–G7, Req 12 AC3/AC7.
  - Steps (read-only; report defects, do not fix):
    - `dotnet build AuditTrail.slnx -c Release` clean (warnings as errors, XML docs, AOT analyzers).
    - `dotnet test --project tests/Pernix.AuditTrail.PostgreSql.Integration.Tests -c Release` and `dotnet test --project tests/Pernix.AuditTrail.Unit.Tests -c Release` green.
    - `ScaffoldTests.cs` gone from PostgreSql test project.
    - Public API equals design.md: `AuditTable`, `PostgreSqlAuditTrailWriter`, `AuditNulCharacterException`, `AuditPartitionMissingException`, `AuditTrailSchema`, `AuditSchemaScript`, `PostgreSqlAuditTrailServiceCollectionExtensions`; nothing else public.
    - `grep -rE 'using System.Linq|System.Reflection|Pernix.OutboxRelay|RETURNING|Prepare\(' src/Pernix.AuditTrail.PostgreSql` → no hits. csproj PackageReferences unchanged (Npgsql 8.0.3, DI abstractions 8.0.0).
    - Every Req 1–11 AC that touches DB or a guard has ≥ 1 test: list AC → test mapping.
  - Acceptance: all checks pass; report AC→test mapping and gaps.
