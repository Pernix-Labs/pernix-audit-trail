---
status: approved
createdAt: 2026-12-08T22:04:51Z
updatedAt: 2026-12-08T22:56:38Z
approvedAt: 2026-12-08T22:07:31Z
completedAt: 2026-12-08T22:56:38Z
---

# Tasks: PostgreSQL query service (Pernix.AuditTrail.PostgreSql, read side)

**Spec ID:** 2026-12-08-postgresql-query
**Requirements:** [requirements.md](./requirements.md)
**Design:** [design.md](./design.md)

<!--
Common rules (each block repeats what it needs):
- Spec refs: docs/specs/2026-12-08-postgresql-query/requirements.md (Req N ACm, G*, NG*), design.md (components by name, D1–D11, F1–F10, call sequence steps 1–9).
- Allowed paths: src/Pernix.AuditTrail (read contract types only), src/Pernix.AuditTrail.PostgreSql, tests/Pernix.AuditTrail.Unit.Tests, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests. Never: Directory.Packages.props, AuditTrail.slnx, README.md, docs/adr, csproj PackageReferences, src/Pernix.AuditTrail.EntityFrameworkCore, schema SQL files (no V003).
- net8.0 src, TreatWarningsAsErrors, nullable, XML docs on every public member, one public type per file, helpers internal. No LINQ, no reflection in src. No new package.
- Messages name parameter, index or state, never values (subject ids, prefixes, scopes, cursor text, snapshot content).
- Core tests: tests/Pernix.AuditTrail.Unit.Tests (core IVT granted). PostgreSql tests (unit and integration): tests/Pernix.AuditTrail.PostgreSql.Integration.Tests (net10.0, xunit v3, postgres:17.11 assembly fixture PostgreSqlFixture, IVT granted). Run: dotnet test --project <test project>.
- Test DDL only via AuditDatabase (AuditTrailSchema.Scripts + <prefix>_create_partitions). Test rows only via PostgreSqlAuditTrailWriter + FixedTimeProvider.
- Comment-verbosity hook: commit with [comment-verbosity-ok] only when extra comment lines are XML docs on public API (plus spec-required notes). Other overflow: trim, never override.
- Commit only declared Files. One task = one small commit.
-->

- [ ] 1 Core: AuditReadDirection, AuditTimeWindow
  - Files: src/Pernix.AuditTrail/AuditReadDirection.cs, src/Pernix.AuditTrail/AuditTimeWindow.cs, tests/Pernix.AuditTrail.Unit.Tests/AuditTimeWindowTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: core read contract value types. Req 3 AC1–3/AC5, design.md "AuditReadDirection", "AuditTimeWindow", D4.
  - Rules: namespace Pernix.AuditTrail, net8.0, XML docs on every public member, no new dependency, no LINQ/reflection. Touch only listed files (P5 runs in parallel, no other core file).
  - Steps:
    - `public enum AuditReadDirection { NewestFirst = 1, OldestFirst = 2 }`. No zero member. XML docs: `default` undefined and rejected by readers.
    - `public readonly struct AuditTimeWindow : IEquatable<AuditTimeWindow>`: ctor `(DateTimeOffset from, DateTimeOffset to)`, `to <= from` (instant compare) → `ArgumentException` naming `to`. `From`, `To` kept as given. Equality by instant, `==`, `!=`, `GetHashCode` consistent with instant equality. XML docs: `[From, To)` inclusive/exclusive, `default` invalid for reads, readers compare UTC instants, µs precision on PostgreSQL.
  - Acceptance: AuditTimeWindowTests: `to < from` and `to == from` throw naming `to`; equal instants with different offsets equal and same hash; `default` has `From == To`; offsets preserved on `From`/`To`. `dotnet build AuditTrail.slnx` clean, unit tests green.

- [ ] 2 Core: AuditRecord, AuditPage
  - Files: src/Pernix.AuditTrail/AuditRecord.cs, src/Pernix.AuditTrail/AuditPage.cs, tests/Pernix.AuditTrail.Unit.Tests/AuditRecordTests.cs, tests/Pernix.AuditTrail.Unit.Tests/AuditPageTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: returned row and page types. Req 9 AC1–2/AC4–6, Req 8 AC4, design.md "AuditRecord", "AuditPage", D3.
  - Rules: namespace Pernix.AuditTrail, net8.0, XML docs on every public member, no new dependency, no LINQ/reflection. Touch only listed files.
  - Steps:
    - `public sealed class AuditRecord`: public ctor `(long id, DateTimeOffset createdAt, AuditSubject subject, string action, AuditActor actor, int stateSchema, string? scope, string? correlationId, string? source, string? description, string? comment, ReadOnlyMemory<byte>? before, ReadOnlyMemory<byte>? after)`. Guards: default subject → `ArgumentException`, default actor → `ArgumentException`, null action → `ArgumentNullException`. No text re-scan, no JSON validation. Properties per design. `IReadOnlyList<AuditChange> Changes(AuditDiffOptions? options = null) => AuditDiff.CompareUtf8(Before, After, options)`, not cached. XML docs: null slot = absent, bytes `null` = JSON null; bytes store-normalised (key order, whitespace) so differ from written bytes, diff unaffected; `Changes` throws `ArgumentException` on invalid bytes.
    - `public sealed class AuditPage`: public ctor `(IReadOnlyList<AuditRecord> records, string? nextCursor)`, null records → `ArgumentNullException`. `Records`, `NextCursor`. XML docs: cursor opaque, provider-defined, valid only for same reader, read, filters, window, direction; null = no more rows; not an access token.
  - Acceptance: AuditRecordTests: each guard; properties round-trip; `Changes()` equals `AuditDiff.CompareUtf8(before, after)` incl. options; absent vs `null` slot distinct in `Changes`; invalid bytes throw only on `Changes()` (ctor accepts them). AuditPageTests: null records throws; values exposed. `dotnet build AuditTrail.slnx` clean, unit tests green.

- [ ] 3 Core: IAuditTrailReader
  - Deps: 1, 2
  - Files: src/Pernix.AuditTrail/IAuditTrailReader.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: provider-neutral read contract next to `IAuditTrailWriter`. Req 1 AC2, Req 6 AC8, Req 10, design.md "IAuditTrailReader", G9, NG8.
  - Rules: namespace Pernix.AuditTrail, net8.0, XML docs on every public member, no SQL/cursor layout/Npgsql in core. Touch only listed file. Expect [comment-verbosity-ok] (public-API XML docs).
  - Steps:
    - Four methods exactly as in design.md code block: `BySubjectAsync`, `BySubjectTypeAsync`, `BySubjectIdPrefixAsync`, `ByScopesAsync`. `cursor` required (`string? cursor`, no default), `ct = default`.
    - Interface XML docs: order is app clock `created_at` then `id`, not commit order; a transaction committing after a page is read may hold rows before the cursor and paging forward does not return them; rows of one write call share `created_at` and order by `id`; window `[from, to)` must stay fixed across pages (sliding `to` invalidates cursor); no authorization performed; caller owns connection and transaction; database error aborts caller's transaction; exceptions per design "Error Handling" (null, provider/state, argument, cursor, cancellation) in provider-neutral terms.
    - `BySubjectIdPrefixAsync` docs: match = id equal to prefix or starting with prefix + separator, byte-wise; prefix read sorts every match in window, narrow window keeps it cheap via partition pruning.
    - `ByScopesAsync` docs: duplicates ignored, `includeUnscoped` adds NULL-scope rows; that branch may be served by a primary-key scan filtered on `scope IS NULL` whose cost grows with the window, narrow window keeps it cheap.
  - Acceptance: `dotnet build AuditTrail.slnx` clean (XML docs complete, warnings as errors).

- [ ] 4 NpgsqlGuards extraction, AuditColumns.Id
  - Files: src/Pernix.AuditTrail.PostgreSql/NpgsqlGuards.cs, src/Pernix.AuditTrail.PostgreSql/PostgreSqlAuditTrailWriter.cs, src/Pernix.AuditTrail.PostgreSql/AuditColumns.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: shared connection/transaction guards, no copies. Req 2 AC5, design.md "NpgsqlGuards", D2, Q5 (internal refactor, not an NG1 writer change).
  - Rules: internal only, writer public API, behaviour and every exception message unchanged byte for byte. No test changes. Touch only listed files.
  - Steps:
    - `internal static class NpgsqlGuards`: `AsNpgsqlTransaction(DbTransaction transaction, string component)`, `ConnectionOf(NpgsqlTransaction transaction, string action)` (completed check via `IsolationLevel` getter, keep existing comment), `AsNpgsqlConnection(DbConnection connection, string component)` (type check). Move writer's private `AsNpgsqlTransaction`, `ConnectionOf`, `TransactionCompleted` and the type check of `AsEnlistedConnection` here. `component`/`action` fill the parts of today's messages that name `PostgreSqlAuditTrailWriter` and "Append".
    - Writer calls `NpgsqlGuards`. `AsEnlistedConnection` keeps `Transaction.Current` and `State` checks in the same order.
    - `AuditColumns`: add `public const string Id = "id";`. Update class comment only if needed to stay accurate (writer INSERT does not use `Id`).
  - Acceptance: `dotnet build AuditTrail.slnx` clean; all existing tests in tests/Pernix.AuditTrail.PostgreSql.Integration.Tests green unchanged (regression proof of identical messages).

- [ ] 5 FilterText, SubjectIdRange
  - Files: src/Pernix.AuditTrail.PostgreSql/FilterText.cs, src/Pernix.AuditTrail.PostgreSql/SubjectIdRange.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/FilterTextTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/SubjectIdRangeTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: filter guards and prefix range. Req 4 AC2, Req 5 AC2, Req 6 AC1–6, Req 7 AC2–3, design.md "FilterText", "SubjectIdRange", D7.
  - Rules: internal static classes, namespace Pernix.AuditTrail.PostgreSql, no LINQ. Messages name parameter (and `scopes[i]`), never values. Tests need no container. Touch only listed files.
  - Steps:
    - `FilterText.Require(string? value, string paramName)`: null → `ArgumentNullException`; empty → `ArgumentException`; U+0000 or lone surrogate → `ArgumentException`.
    - `FilterText.Separator(char c)`: U+0000 or any surrogate → `ArgumentException` naming `separator`.
    - Prefix check: `Require`, then ends with separator → `ArgumentException` naming `subjectIdPrefix`.
    - `FilterText.Subject(AuditSubject subject)`: `Type is null` (default) → `ArgumentException` naming `subject`; NUL in type or id → `ArgumentException` naming `subject`.
    - `FilterText.Scopes(IReadOnlyList<string> scopes)`: null → `ArgumentNullException`; count 0 or > 100 → `ArgumentException` naming `scopes`; null/empty/NUL/lone-surrogate element → `ArgumentException` naming `scopes`, message has `scopes[i]`. Returns new `string[]` sorted `StringComparer.Ordinal`, distinct. Limits as private constants.
    - `SubjectIdRange.For(string prefix, char separator) → (string Lower, string Upper)`: `Lower = prefix + separator`, `Upper = prefix + Next(separator)`. `Next`: `c + 1`; `U+D7FF → U+E000`; `U+FFFF → "\U00010000"`.
  - Acceptance: FilterTextTests: null, empty, NUL, lone high/low surrogate, valid surrogate pair accepted; separator U+0000 and surrogates rejected; prefix ending with separator rejected; default subject rejected; scope set 0/1/100/101, null and empty element with index in message, duplicates and order normalised; no input value in any message. SubjectIdRangeTests: `Next` for ASCII (`/`→`0`, `:`→`;`), `U+D7FF`, `U+FFFF`, multi-byte (`·`, `→`); `Lower`/`Upper` for sample prefixes; UTF-8 ordinal order of `Lower < prefix+sep+x < Upper`. Tests green.

- [ ] 6 AuditCursor, ReadKind, AuditInvalidCursorException
  - Deps: 1
  - Files: src/Pernix.AuditTrail.PostgreSql/AuditCursor.cs, src/Pernix.AuditTrail.PostgreSql/ReadKind.cs, src/Pernix.AuditTrail.PostgreSql/CursorFault.cs, src/Pernix.AuditTrail.PostgreSql/AuditInvalidCursorException.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/AuditCursorTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/QueryHashTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: opaque cursor codec bound to its query. Req 8 AC5–10, Req 11 AC4 (codec part), design.md "AuditCursor (internal, AuditCursor.cs) and ReadKind", "AuditInvalidCursorException", D1, D5, D10, Q1, Q4.
  - Rules: namespace Pernix.AuditTrail.PostgreSql. Only `AuditInvalidCursorException` public (XML docs, expect [comment-verbosity-ok]). In-box APIs only: `SHA256.HashData`, `BinaryPrimitives`, `Convert.TryFromBase64Chars` (no `Base64Url`, no `System.IO.Hashing`, no `HashCode`). No LINQ. Tests need no container. Touch only listed files.
  - Steps:
    - `internal enum ReadKind { Subject = 1, SubjectType = 2, SubjectIdPrefix = 3, Scopes = 4 }`. `internal enum CursorFault { Malformed, UnknownVersion, Integrity, QueryMismatch }`.
    - `public sealed class AuditInvalidCursorException : ArgumentException`: internal ctor `(CursorFault fault)`, `ParamName` `cursor`, internal `Fault` property for tests, fixed message per fault (no cursor text, no decoded values; mismatch text: "The cursor was issued for a different read, filter, window, direction or table. Restart paging without a cursor."). XML docs: thrown before any SQL, caller restarts from first page, not an access token.
    - `internal static class AuditCursor`: v1 payload 33 bytes big-endian per design table (version, kind, direction, `created_at` µs since Unix epoch UTC, `id`, 8-byte query hash, 6-byte checksum = first 6 bytes of SHA-256 over bytes 0..26). base64url without padding, exactly 44 chars.
    - `Encode(ReadKind kind, AuditReadDirection direction, DateTime createdAtUtc, long id, ulong queryHash) → string`.
    - `Decode(string cursor, ReadKind kind, AuditReadDirection direction, ulong queryHash) → (DateTime CreatedAtUtc, long Id)`. Check order: length 44 and alphabet `[A-Za-z0-9_-]` → decode → version → checksum → kind → direction → hash → µs within `DateTime` range. Fault mapping: encoding/length/range → `Malformed`, version → `UnknownVersion`, checksum → `Integrity`, kind/direction/hash → `QueryMismatch`.
    - `QueryHash(string table, ReadKind kind, <filter fields>, AuditTimeWindow window) → ulong`: first 8 bytes of SHA-256 over length-prefixed UTF-8 fields: table text, kind byte, filters in signature order (separator as UTF-16 code unit, `includeUnscoped` byte, scope count + sorted distinct scopes as given by `FilterText.Scopes` caller), window `From`/`To` as UTC ticks. Shape overloads or a small builder per read kind, no allocation beyond the hash buffer where practical.
  - Acceptance: AuditCursorTests: round trip (µs exact, negative and max `id`, both directions, every kind); 44 chars, alphabet only; flipped char at every position → `AuditInvalidCursorException`; truncated, extended, non-base64 char, `=` padding, empty → `Malformed`; version 2 (valid checksum) → `UnknownVersion`; wrong kind, direction, hash → `QueryMismatch`; `ParamName` `cursor`; message contains neither cursor text nor decoded values. QueryHashTests: stable across calls; changes with table, kind, each filter field, separator, `includeUnscoped`, window bounds; equal for offset-shifted window with same instants; equal for reordered/duplicated scope set after normalisation. Tests green.

- [ ] 7 ReaderSql
  - Deps: 4
  - Files: src/Pernix.AuditTrail.PostgreSql/ReaderSql.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReaderSqlTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: 20 SELECT texts built once per reader. Req 1 AC3, Req 3 AC6, Req 6 AC6–7, Req 7 AC5, design.md "ReaderSql" (SQL block verbatim), D8.
  - Rules: internal static, namespace Pernix.AuditTrail.PostgreSql. Column and predicate names from `AuditColumns` (incl. `Id`). No `LIKE`, no `OR $n IS NULL`. Tests need no container. Touch only listed files.
  - Steps:
    - Internal `Shape { Subject, SubjectType, Prefix, Scopes, ScopesUnscoped }`, `Page { First, Next }`; `Build(string table) → string[]` of 5 × 2 × 2 texts, plus `Index(Shape, AuditReadDirection, Page)`.
    - SQL per design.md: column list order `id, created_at, subject_type, subject_id, action, actor_id, actor_type, on_behalf_of, scope, correlation_id, source, state_schema, description, comment, before, after`; `<ord>` `created_at DESC, id DESC` / `created_at, id`; keyset `AND (created_at, id) < | > ($k, $k+1)` on next page only; positional parameters numbered as in design; prefix parameters `COLLATE "C"`; scopes `unnest($1::text[]) CROSS JOIN LATERAL (… ORDER BY … LIMIT $n)` then outer `ORDER BY … LIMIT $n`; unscoped adds `UNION ALL` NULL-scope branch with own `ORDER BY … LIMIT $n`, outer `ORDER BY … LIMIT $n`. Qualify inner columns where an alias is in scope.
    - Expose parameter-ordinal facts the reader needs (e.g. keyset and limit positions per shape) as constants, not string parsing.
  - Acceptance: ReaderSqlTests: 20 distinct texts; each contains the table text; First texts lack row comparison, Next texts contain it with `<` for NewestFirst and `>` for OldestFirst; highest `$n` per text equals the declared limit ordinal; no `LIKE`. Full SQL validity proven by later integration tasks. Tests green.

- [ ] 8 PostgreSqlAuditTrailReader
  - Deps: 3, 4, 5, 6, 7
  - Files: src/Pernix.AuditTrail.PostgreSql/PostgreSqlAuditTrailReader.cs, src/Pernix.AuditTrail.PostgreSql/NpgsqlGuards.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReaderConstructionTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: the query service. Req 1 AC1/AC3–5, Req 2, Req 3, Req 4–7 (behaviour), Req 8 AC1–3/AC9, Req 9 AC1–3, Req 10, design.md "PostgreSqlAuditTrailReader", read call sequence steps 1–9, D6, D9, D11, F1–F4.
  - Rules: namespace Pernix.AuditTrail.PostgreSql. XML docs on every public member (expect [comment-verbosity-ok]). No LINQ, no reflection, no `Prepare()`. Never open/close/begin/commit/enlist. Steps 1–6 of call sequence send nothing. Touch only listed files.
  - Steps:
    - `public sealed class PostgreSqlAuditTrailReader : IAuditTrailReader`: ctor `(AuditTable table)`, default → `ArgumentException` naming `table` (same text as writer ctor); `AuditTable Table`; `readonly string[]` from `ReaderSql.Build(table.ToString())`. No other state.
    - `NpgsqlGuards`: add reader checks `State != Open` → `InvalidOperationException("The connection is {State}. Open it before reading.")` and transaction on another connection (`ReferenceEquals`) → `InvalidOperationException("The transaction belongs to another connection.")`. Writer call sites untouched.
    - Each method follows call sequence: null guards → `AsNpgsqlConnection(…, nameof(PostgreSqlAuditTrailReader))`, open check, transaction guards → `FilterText` → window (`From >= To` covers `default`, `ArgumentException` naming `window`), direction defined (`ArgumentOutOfRangeException` naming `direction`), page size 1..1000 (`ArgumentOutOfRangeException` naming `pageSize`, constants) → `AuditCursor.QueryHash`, decode cursor when given → `ct.ThrowIfCancellationRequested()` → pick text, bind typed `NpgsqlParameter<T>` (text, `text[]`, `TimestampTz` as UTC `DateTime` from `From.UtcDateTime`/`To.UtcDateTime`, `Bigint`, `Integer` limit `pageSize + 1`) → `ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct)`.
    - Prefix: `SubjectIdRange.For`; scopes: normalised array from `FilterText.Scopes`, shape `ScopesUnscoped` when `includeUnscoped`.
    - Map up to `pageSize` rows by fixed ordinal in SELECT order: `GetFieldValue<DateTime>` → `new DateTimeOffset(dt)`; `jsonb` `IsDBNull` ? null : `GetFieldValue<byte[]>`; nullable text `IsDBNull` ? null : `GetString`; build `AuditSubject`, `AuditActor`, `AuditRecord`. If a further row exists (D9, not mapped): `NextCursor = AuditCursor.Encode(kind, direction, last.CreatedAt, last.Id, hash)`; else null.
    - Provider exceptions unwrapped. XML docs: `<inheritdoc/>` plus PostgreSQL remarks (index per read, prefix top-N sort cost, unscoped-branch PK-scan cost, µs precision, cursor bound to table, no authorization, `AuditInvalidCursorException`).
  - Acceptance: ReaderConstructionTests (no container): default table throws naming `table`; `Table` exposed; null connection → `ArgumentNullException`; non-Npgsql `DbConnection` stub → `InvalidOperationException` naming type; closed `NpgsqlConnection` → `InvalidOperationException` naming state. Argument guards on an open connection are tested in tasks 10–13. `dotnet build AuditTrail.slnx` clean; existing tests green.

- [ ] 9 Reader DI registration
  - Deps: 8
  - Files: src/Pernix.AuditTrail.PostgreSql/PostgreSqlAuditTrailServiceCollectionExtensions.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReaderRegistrationTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 1 AC6–7, Req 11 AC11, design.md "PostgreSqlAuditTrailServiceCollectionExtensions".
  - Rules: abstractions-only DI APIs, writer methods unchanged. XML docs on new members (expect [comment-verbosity-ok]). Touch only listed files; existing RegistrationTests.cs stays as is.
  - Steps:
    - `AddPostgreSqlAuditTrailReader(this IServiceCollection services, string table)`: null `services` → `ArgumentNullException`; `AuditTable.Parse` at call; `services.AddSingleton<IAuditTrailReader>(new PostgreSqlAuditTrailReader(parsed))`; return `services`.
    - `AddKeyedPostgreSqlAuditTrailReader(this IServiceCollection services, object key, string table)`: plus null `key` → `ArgumentNullException`; `AddKeyedSingleton<IAuditTrailReader>(key, instance)`.
    - Reword class summary/remarks so the `TimeProvider` text applies to writer methods only.
  - Acceptance: ReaderRegistrationTests (no container, same descriptor-reading pattern as RegistrationTests.cs): singleton `IAuditTrailReader` descriptor with `PostgreSqlAuditTrailReader` instance whose `Table` equals parsed table; keyed descriptor under key; invalid table throws `ArgumentException` at call and registers nothing; null `services`, null `key`; reader registration adds no `TimeProvider`; writer registrations still produce the same descriptors as before. Tests green.

- [ ] 10 Read tests: exact subject, subject type, window, snapshots
  - Deps: 8
  - Files: tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReaderSeed.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ExactSubjectReadTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/SubjectTypeReadTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/WindowTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/SnapshotReadTests.cs, src/Pernix.AuditTrail.PostgreSql/PostgreSqlAuditTrailReader.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: prove Req 3, 4, 5, 9 on postgres:17.11. Req 11 AC1–2/AC5/AC8, design.md "Testing Strategy" (Integration). Reader file listed only to fix defects these tests expose; no design change.
  - Rules: DDL only via `AuditDatabase`; rows only via `PostgreSqlAuditTrailWriter` + `FixedTimeProvider`. `AuditDatabase` creates current UTC month + N partitions: place the fixed clock inside covered months. No new package. Touch only listed files.
  - Steps:
    - `ReaderSeed.cs` (small helper reused by tasks 11–14): writes entries at chosen instants via writer + `FixedTimeProvider` (single and batch), returns written `(entry, createdAt)` data for assertions; helper to page a read to the end and collect records.
    - ExactSubjectReadTests, SubjectTypeReadTests: exact rows, both directions, rows across two monthly partitions, other subjects/types excluded, byte-equal match (`ß` vs `ss`, case differs), default subject / null / empty type guards.
    - WindowTests: row at `from` included, at `to` excluded; non-UTC offsets compared as instants; sub-µs ticks on bounds (PostgreSQL truncation only); `default` window → `ArgumentException` naming `window`; page size 0/1001 and undefined direction rejected (naming parameter) with nothing sent.
    - SnapshotReadTests: absent vs `jsonb 'null'` distinct on read; `Changes()` equals `AuditDiff.Compare` on written snapshots; `jsonb` key-order normalisation leaves diff unchanged; every column of `AuditRecord` round-trips (`CreatedAt` UTC, µs).
  - Acceptance: four classes green on Docker (`dotnet test --project tests/Pernix.AuditTrail.PostgreSql.Integration.Tests`). Any reader fix keeps earlier tests green.

- [ ] 11 Read tests: prefix, scope set
  - Deps: 10
  - Files: tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/PrefixReadTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ScopeReadTests.cs, src/Pernix.AuditTrail.PostgreSql/PostgreSqlAuditTrailReader.cs, src/Pernix.AuditTrail.PostgreSql/ReaderSql.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: prove Req 6, Req 7 on postgres:17.11. Req 11 AC6–7, design.md "Testing Strategy". Src files listed only to fix defects these tests expose; no design change.
  - Rules: DDL only via `AuditDatabase`; rows only via writer + `FixedTimeProvider` (use `ReaderSeed`). Touch only listed files.
  - Steps:
    - PrefixReadTests: prefix `order-1` + `/` excludes `order-10`, `order-1x`, `order-1.`; prefix equal to an id included; nested levels (`a/b`, `a/b/c`); separator `:` with neighbour ids using `;` and `9`; multi-byte separator (`·`, `→`) and prefix (`ü`, emoji); `%`, `_`, `\` literal; other subject type excluded; prefix ending with separator rejected; both directions.
    - ScopeReadTests: matching scopes only; duplicates in set → each row once; NULL scope excluded with `includeUnscoped: false`, included once with `true`; set of 100 accepted, 101 rejected; reordered set pages with the same cursor; both directions.
  - Acceptance: both classes green on Docker. Any src fix keeps earlier tests green.

- [ ] 12 Paging and cursor rejection tests
  - Deps: 11
  - Files: tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/PagingTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/CursorRejectionTests.cs, src/Pernix.AuditTrail.PostgreSql/PostgreSqlAuditTrailReader.cs, src/Pernix.AuditTrail.PostgreSql/AuditCursor.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: prove Req 8 on postgres:17.11. Req 11 AC3–4, design.md "Testing Strategy". Src files listed only to fix defects these tests expose; no design change.
  - Rules: DDL only via `AuditDatabase`; rows only via writer + `FixedTimeProvider` (use `ReaderSeed`). Touch only listed files.
  - Steps:
    - PagingTests: every read kind, both directions, page sizes 1, 2 and > total → every row once, in order, no duplicate or skip; batch-written rows sharing `created_at` page by `id`; last page `NextCursor` null; first page with exactly page size rows and no more → null cursor (no count); page size changed mid-paging.
    - CursorRejectionTests: cursor from another read kind, filter, window, direction, table, and `includeUnscoped` flip → `AuditInvalidCursorException`; flipped byte, truncated, extended, wrong version, non-base64 → same. No-SQL proof: reader built on a table that does not exist, called inside an open transaction with a bad cursor; assert cursor exception, then `SELECT 1` in the same transaction succeeds (any sent SQL would raise `42P01` and abort it).
  - Acceptance: both classes green on Docker. Any src fix keeps earlier tests green.

- [ ] 13 Reader guard tests
  - Deps: 12
  - Files: tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReaderGuardTests.cs, src/Pernix.AuditTrail.PostgreSql/PostgreSqlAuditTrailReader.cs, src/Pernix.AuditTrail.PostgreSql/NpgsqlGuards.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: prove Req 2 on postgres:17.11. Req 11 AC10, design.md "Testing Strategy" (ReaderGuardTests), F3, F4. Src files listed only to fix defects these tests expose; no design change, writer messages unchanged.
  - Rules: DDL only via `AuditDatabase`; rows only via writer + `FixedTimeProvider` (use `ReaderSeed`). Touch only listed files.
  - Steps:
    - Non-Npgsql `DbConnection` and `DbTransaction` stubs → `InvalidOperationException` naming type; closed connection → names state; committed and rolled-back transaction → `InvalidOperationException`; transaction from another connection → `InvalidOperationException`; null connection → `ArgumentNullException`.
    - Cancelled token → `OperationCanceledException`, nothing sent (missing-table + `SELECT 1` proof as in cursor tests).
    - Filter text with U+0000 or lone surrogate rejected before send; caller transaction still usable after (F4).
    - Read inside caller transaction sees that transaction's uncommitted rows; transaction still open and usable after the read; reader never commits (rollback removes rows).
    - Database error (e.g. reader on missing table, no cursor) propagates as unwrapped `PostgresException`.
  - Acceptance: class green on Docker. Writer test suites stay green.

- [ ] 14 Read plan tests
  - Deps: 13
  - Files: tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReadPlanTests.cs, src/Pernix.AuditTrail.PostgreSql/ReaderSql.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: prove every read uses only P3 indexes. Req 4 AC3, Req 5 AC3, Req 6 AC7, Req 7 AC5, Req 11 AC9, G4, design.md "Testing Strategy" (ReadPlanTests), F5–F10, R2. `ReaderSql.cs` listed only to fix a predicate shape these tests expose; no new index. If a read cannot use a P3 index, stop and escalate (storage model decision), do not add `V003`.
  - Rules: DDL only via `AuditDatabase`; rows only via writer + `FixedTimeProvider` (use `ReaderSeed`). Touch only listed files.
  - Steps:
    - Seed ≥ 20k rows over two monthly partitions with spread subject types, ids, scopes and some NULL scopes; `ANALYZE`.
    - For each read shape (incl. scopes unscoped) × direction × first/next page: `EXPLAIN (FORMAT JSON)` with real parameters (custom plan) and `EXPLAIN (GENERIC_PLAN, FORMAT JSON)` (generic plan). Use the reader's SQL texts from `ReaderSql`.
    - Resolve child index names through `pg_inherits` on parent `<prefix>_subject_idx`, `<prefix>_subject_type_idx`, `<prefix>_scope_idx`, PK (F10).
    - Walk plan JSON: every `Index Name` on the audit relation is a child of the expected parent index (scopes unscoped branch: child of `<prefix>_scope_idx` or PK, F9); no `Seq Scan`; no `Sort` for exact subject and subject type; next-page plans show the row comparison inside `Index Cond` for exact subject and subject type.
    - Assert index family, seq-scan absence and sort absence only, never costs or node order (R2).
  - Acceptance: class green on Docker, stable across 3 consecutive runs.

- [ ] 15 Package verification
  - Deps: 9, 14
  - Verify: standard
  - Purpose: whole-spec gate G1–G9, NFRs.
  - Rules: read-only. Report defects, do not fix.
  - Steps:
    - `dotnet build AuditTrail.slnx -c Release` clean (warnings as errors, XML docs, AOT/trim analyzers).
    - `dotnet test --project tests/Pernix.AuditTrail.Unit.Tests -c Release` and `dotnet test --project tests/Pernix.AuditTrail.PostgreSql.Integration.Tests -c Release` green.
    - Public API added equals design.md: core `IAuditTrailReader`, `AuditPage`, `AuditRecord`, `AuditReadDirection`, `AuditTimeWindow`; PostgreSql `PostgreSqlAuditTrailReader`, `AuditInvalidCursorException`, `AddPostgreSqlAuditTrailReader`, `AddKeyedPostgreSqlAuditTrailReader`. Nothing else new public. Writer public API unchanged.
    - `git diff main --stat`: no change to Directory.Packages.props, AuditTrail.slnx, README.md, docs/adr, csproj files, schema SQL files, src/Pernix.AuditTrail.EntityFrameworkCore; core changes limited to the five new files.
    - `grep -rE 'using System.Linq|System.Reflection|Prepare\(|LIKE|JsonDocument|JsonElement' src/Pernix.AuditTrail.PostgreSql/PostgreSqlAuditTrailReader.cs src/Pernix.AuditTrail.PostgreSql/ReaderSql.cs src/Pernix.AuditTrail.PostgreSql/AuditCursor.cs src/Pernix.AuditTrail.PostgreSql/FilterText.cs src/Pernix.AuditTrail.PostgreSql/SubjectIdRange.cs` → no hits.
    - Every Req 1–11 AC has ≥ 1 test or a doc check (XML docs text for Req 6 AC8, Req 9 AC6, Req 10): list AC → test mapping.
  - Acceptance: all checks pass; report AC→test mapping and gaps.
