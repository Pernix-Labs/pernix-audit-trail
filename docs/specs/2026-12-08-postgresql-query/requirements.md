---
status: approved
createdAt: 2026-12-08T21:50:55Z
updatedAt: 2026-12-08T21:55:16Z
approvedAt: 2026-12-08T21:55:16Z
---

# Requirements: PostgreSQL query service (Pernix.AuditTrail.PostgreSql, read side)

**Spec ID:** 2026-12-08-postgresql-query
**Author:** Architect (Orca task task_27c777cbf95a)

## Introduction

P4 of Pernix.AuditTrail v1. Adds the read contract to core `src/Pernix.AuditTrail` (`IAuditTrailReader`, `AuditPage`, `AuditRecord`, `AuditReadDirection`, `AuditTimeWindow`) and the read side to `src/Pernix.AuditTrail.PostgreSql`: query service with keyset paging on `(created_at, id)`, opaque cursor, no count. Four reads, each within a time window: exact subject, subject type, separator-aware subject-id prefix (always with `subject_type`), scope set. Reader returns stored rows with `before`/`after` as `jsonb` bytes and builds `AuditChange` through core `AuditDiff.CompareUtf8`, never materialising snapshot objects. DI registration next to the writer's. Testcontainers tests on `postgres:17.11`. One PR to `main`.

Current state:
- P3 merged (#4): `AuditTable`, `PostgreSqlAuditTrailWriter`, `AuditTrailSchema` (`V001`, `V002`), `PostgreSqlAuditTrailServiceCollectionExtensions` (`AddPostgreSqlAuditTrailWriter`, `AddKeyedPostgreSqlAuditTrailWriter`). Table partitioned monthly on `created_at`, PK `(created_at, id)`, `subject_type`/`subject_id` `COLLATE "C"`.
- P3 indexes (the only ones P4 may use): `<prefix>_subject_idx (subject_type, subject_id, created_at, id)`, `<prefix>_subject_type_idx (subject_type, created_at, id)`, `<prefix>_scope_idx (scope, created_at, id)`, PK `(created_at, id)`.
- Core: `AuditSubject`, `AuditActor`, `AuditChange`, `AuditDiff.CompareUtf8(ReadOnlyMemory<byte>?, ReadOnlyMemory<byte>?, AuditDiffOptions?)`, `IAuditTrailWriter`. Core-package NG6 (no query interface in core) is superseded for the reader contract by the Q8 ruling.

## Alignment with Product Vision

Implements `pernix-architecture/blocks/audit-trail.md` direction point 8 (reads) and the read half of point 5 (diff on read). Principle 2: no silent default where order changes semantics, caller owns connection and transaction. Principle 4: SQL text built once, no object materialisation. Principle 6: errors name parameters, never values. Fixes blueprint §10 limits: keyset instead of offset + `COUNT(*)`, whole-type read on its own index, separator-aware prefix instead of bare `StartsWith`.

## Goals

- **G1.** Query service runs the four reads, each bounded by a time window, returning one page plus an opaque next cursor, no count.
- **G2.** Pages are ordered by `(created_at, id)` in a caller-named direction. Ordering is documented as app clock, not commit order.
- **G3.** Prefix read matches only ids equal to the prefix or continuing it after the separator. Never over-matches (`order-1` never matches `order-10`).
- **G4.** Every read uses only P3 indexes. Integration tests prove the index in the plan.
- **G5.** Cursor round-trips across pages, is bound to its query, and a malformed, tampered or foreign cursor fails with a named error before any SQL runs.
- **G6.** Returned rows expose `before`/`after` as `jsonb` bytes and produce `AuditChange` lists via `AuditDiff.CompareUtf8`. No deserialisation, no `JsonDocument`, no UTF-8 to string transcode of snapshots.
- **G7.** DI registration in `PostgreSqlAuditTrailServiceCollectionExtensions`, abstractions only.
- **G9.** Read contract in core, provider-neutral. Core never learns the cursor layout, SQL or Npgsql.
- **G8.** Integration tests on real PostgreSQL prove each criterion below.

## Non-goals

- **NG1.** Writer, schema script, index changes. P3 owns. Any extra index needs an approved escalation and ships as additive `V003`. None requested by this draft (see Q4).
- **NG2.** EF Core read path or `DbContext` overloads. P5 does not read and does not touch core.
- **NG3.** Redaction. P6.
- **NG4.** Benchmarks, docs recipes, README guarantees text. P7.
- **NG5.** Total count, offset paging, page numbers. Direction point 8.
- **NG6.** Authorization, per-subject or per-scope access checks, scope semantics. Direction "Does not own". Caller decides which queries a user may run.
- **NG7.** Window-only read over all subjects (PK scan), action/actor/correlation filters, combined filters (e.g. subject type within scope set). Not in direction point 8. Would need new indexes or residual filters.
- **NG8.** Provider details in core. Per the Q8 ruling, core holds only the read contract types (`IAuditTrailReader`, `AuditPage`, `AuditRecord`, `AuditReadDirection`, `AuditTimeWindow`). Core holds no SQL, no cursor layout, no cursor validation, no cursor error type and no Npgsql reference. Cursor format, its validation, the named cursor error and `PostgreSqlAuditTrailReader` live in `Pernix.AuditTrail.PostgreSql`. This supersedes core-package NG6 for the reader contract only.
- **NG9.** Commit-order or gap-free reads (e.g. `xmin`/snapshot fencing). Direction point 8 fixes app-clock order and documents it.
- **NG10.** Opening, committing or enlisting connections or transactions. Principle 2.

## Requirements

### Requirement 1: Reader construction and registration

**User Story:** As adopter, I want the reader bound to the same validated table as the writer, so that a bad table name fails at startup.

#### Acceptance Criteria

1. Package SHALL expose `public sealed class PostgreSqlAuditTrailReader : IAuditTrailReader` with ctor `(AuditTable table)`.
2. `IAuditTrailReader` SHALL live in core next to `IAuditTrailWriter` and declare four methods: `BySubjectAsync`, `BySubjectTypeAsync`, `BySubjectIdPrefixAsync`, `ByScopesAsync`. Each SHALL take `(DbConnection connection, DbTransaction? transaction, <filter…>, AuditTimeWindow window, AuditReadDirection direction, int pageSize, string? cursor, CancellationToken ct)` and return `Task<AuditPage>`.
3. WHEN reader constructed THEN reader SHALL build every SELECT text (each read kind × direction) once.
4. IF table default THEN construction SHALL throw `ArgumentException` naming `table`.
5. Reader SHALL hold no mutable state after construction and SHALL be safe for concurrent use.
6. WHEN adopter calls `AddPostgreSqlAuditTrailReader(services, table)` THEN package SHALL parse the text at call time and register `IAuditTrailReader` as singleton backed by `PostgreSqlAuditTrailReader`. `AddKeyedPostgreSqlAuditTrailReader(services, key, table)` SHALL register `IAuditTrailReader` as keyed singleton under the key. IF text invalid THEN `ArgumentException`. IF `services` or key null THEN `ArgumentNullException`.
7. Registration SHALL live in `PostgreSqlAuditTrailServiceCollectionExtensions` and use only `Microsoft.Extensions.DependencyInjection.Abstractions` APIs. Writer registration SHALL stay unchanged.

### Requirement 2: Caller-owned connection

**User Story:** As adopter, I want reads to run on my open connection and optional transaction, so that session settings, RLS and isolation stay mine.

#### Acceptance Criteria

1. WHEN read called THEN reader SHALL run one command on the caller's open connection, in the caller's transaction when given. Parameters SHALL be typed `DbConnection`/`DbTransaction?` and guarded to Npgsql at call time, like the writer.
2. Reader SHALL NOT open, close, begin, commit, roll back or enlist anything.
3. IF connection null THEN `ArgumentNullException`. IF connection not `NpgsqlConnection` or not `Open` THEN `InvalidOperationException` naming the type or state, not values.
4. IF a transaction is given AND it is not an `NpgsqlTransaction` on that connection, or already completed THEN `InvalidOperationException`, nothing sent.
5. Reader SHALL reuse the writer's connection and transaction guards (no copies).
6. WHEN `ct` cancelled THEN reader SHALL throw `OperationCanceledException`.
7. WHEN database rejects the query THEN provider exception SHALL propagate unwrapped.

### Requirement 3: Time window, page size and direction

**User Story:** As reader of history, I want every read bounded by a window, page size and direction I name, so that cost is bounded and order is never implicit.

#### Acceptance Criteria

1. Every read SHALL take an `AuditTimeWindow` (core) `[from, to)` (inclusive `from`, exclusive `to`) applied to `created_at`.
2. IF `to <= from` THEN `AuditTimeWindow` construction SHALL throw `ArgumentException` naming the bound. IF the read receives `default(AuditTimeWindow)` THEN `ArgumentException` naming `window`.
3. WHEN window bound has non-zero offset THEN reader SHALL compare its UTC instant.
4. Every read SHALL take a page size. IF page size < 1 or > 1000 THEN `ArgumentOutOfRangeException` naming `pageSize`. Limits are fixed constants, not options (Q3).
5. Every read SHALL take a required `AuditReadDirection { NewestFirst, OldestFirst }` (core), with no default parameter value (Principle 2, Q2). IF value is not a defined member THEN `ArgumentOutOfRangeException` naming `direction`.
6. WHEN direction newest first THEN rows SHALL be ordered `created_at DESC, id DESC`. WHEN oldest first THEN `created_at ASC, id ASC`.
7. WHEN row `created_at` equals `from` THEN row SHALL be included. WHEN it equals `to` THEN row SHALL be excluded.
8. Bounds SHALL keep microsecond precision (PostgreSQL `timestamptz`). Sub-microsecond ticks SHALL NOT shift a row across a bound by more than PostgreSQL's own truncation of the parameter.

### Requirement 4: Exact-subject read

**User Story:** As reader, I want one subject's history, so that I can show what happened to one aggregate.

#### Acceptance Criteria

1. WHEN read by `AuditSubject` THEN reader SHALL return rows with `subject_type` and `subject_id` byte-equal to the subject's type and id, within window, in direction.
2. IF subject default THEN `ArgumentException` naming the subject parameter.
3. Query SHALL be served by `<prefix>_subject_idx` with no sort node for ordering.

### Requirement 5: Subject-type read

**User Story:** As reader, I want all history of one aggregate type, so that I can review a type without scanning the table.

#### Acceptance Criteria

1. WHEN read by subject type THEN reader SHALL return rows with `subject_type` byte-equal to the given type, within window, in direction.
2. IF type null THEN `ArgumentNullException`. IF empty THEN `ArgumentException`.
3. Query SHALL be served by `<prefix>_subject_type_idx` with no sort node for ordering.

### Requirement 6: Separator-aware subject-id prefix read

**User Story:** As reader, I want history of a subject and its children under a hierarchical id, so that `tenant-1/orders` covers `tenant-1/orders/5` but never `tenant-1/orders-archive`.

#### Acceptance Criteria

1. WHEN read by subject type, id prefix and separator THEN reader SHALL return rows with `subject_type` equal to the type AND `subject_id` that either equals the prefix or starts with prefix + separator, compared byte-wise (`COLLATE "C"`), within window, in direction (Q5). Separator SHALL be one `char` passed per call, not configured at registration.
2. Reader SHALL NOT return a row whose `subject_id` starts with the prefix followed by anything other than the separator (e.g. prefix `order-1`, separator `/`: `order-10`, `order-1x`, `order-1.` excluded).
3. Prefix read SHALL always carry `subject_type` (P3 Q6 ruling). No API SHALL read by prefix without it.
4. IF prefix or type null THEN `ArgumentNullException`. IF prefix or type empty, or prefix ends with the separator THEN `ArgumentException` naming the parameter.
5. IF separator is U+0000 or a surrogate THEN `ArgumentException` naming `separator`.
6. WHEN prefix contains `%`, `_`, `\`, the separator itself, or non-ASCII characters THEN they SHALL match literally (range predicate, no `LIKE`).
7. Query SHALL bound `subject_id` with range predicates on `<prefix>_subject_idx` (equality branch plus `[prefix+sep, prefix+next(sep))`). Ordering MAY use a top-N sort over matching rows in window (Q4). No index beyond P3 SHALL be added.
8. XML docs on the prefix read (interface and reader) SHALL state that a prefix read sorts every match in the window, and that a narrow window keeps it cheap because partition pruning applies (Q4).

### Requirement 7: Scope-set read

**User Story:** As reader, I want history across a set of scopes, so that a tenant-scoped view covers all scopes the caller resolved.

#### Acceptance Criteria

1. WHEN read by scope set THEN reader SHALL return rows whose `scope` byte-equals any element of the set, within window, in direction.
2. IF set null THEN `ArgumentNullException`. IF set empty, has more than 100 elements, or has a null or empty element THEN `ArgumentException` naming the parameter and index (Q6, Q3).
3. WHEN set has duplicates THEN each row SHALL appear once.
4. `ByScopesAsync` SHALL take a required `bool includeUnscoped` with no default. WHEN false THEN rows with `scope` NULL SHALL NOT be returned. WHEN true THEN they SHALL be returned alongside matching scopes, once each (Q6).
5. Query text SHALL be fixed regardless of set size (set sent as one `text[]` parameter) and SHALL read at most page size + 1 rows per scope from `<prefix>_scope_idx` before the merge.

### Requirement 8: Page and cursor

**User Story:** As API author, I want an opaque cursor for the next page, so that clients page without offsets and cannot steer the query.

#### Acceptance Criteria

1. WHEN read called without cursor THEN reader SHALL return the first page of the window in direction.
2. WHEN more rows exist after the page THEN page SHALL carry a next cursor. WHEN none THEN next cursor SHALL be null. Reader SHALL decide this by fetching at most page size + 1 rows, no count.
3. WHEN read called with the next cursor and the same query (read kind, filter values, window, direction) THEN reader SHALL return rows strictly after the last returned `(created_at, id)` in direction, with no duplicate and no skip among rows committed before the first page was read.
4. `AuditPage.NextCursor` SHALL be an opaque `string?` in core. Core SHALL NOT parse, validate or describe its layout.
5. PostgreSql cursor SHALL be base64url text of a versioned binary payload: `created_at` in µs, `id`, read kind, direction, 64-bit hash of filter values + window + table, plus checksum (Q7). Format and validation SHALL live in `Pernix.AuditTrail.PostgreSql`.
6. Cursor SHALL bind to its query. IF cursor used with a different read kind, filter, window, direction or table THEN reader SHALL throw the named cursor error.
7. IF cursor is not valid encoding, has unknown version, wrong length, or fails its integrity check THEN reader SHALL throw the named cursor error before any SQL runs.
8. Named cursor error SHALL be a public type in `Pernix.AuditTrail.PostgreSql`, derive from `ArgumentException` with `ParamName` `cursor`, and its message SHALL NOT contain cursor text or decoded values.
9. Page size MAY differ between calls with one cursor.
10. Cursor integrity SHALL detect accidental and casual edits. It uses no secret and no key. It is not an authorization token (Q7).

### Requirement 9: Returned rows and diff

**User Story:** As reader, I want each row's fields and a structural diff from stored bytes, so that I render changes without deserialising state.

#### Acceptance Criteria

1. WHEN row returned THEN it SHALL expose `id`, `created_at` (UTC), subject, action, actor (`actor_id`, `actor_type`, `on_behalf_of`), `state_schema`, `scope`, `correlation_id`, `source`, `description`, `comment`, `before`, `after`.
2. WHEN `before`/`after` column SQL `NULL` THEN slot SHALL be absent. WHEN `jsonb 'null'` THEN slot SHALL be present holding `null`. The two SHALL stay distinct.
3. `before`/`after` SHALL be read as UTF-8 bytes from Npgsql (no `string`, no `JsonDocument`, no `JsonElement`, no deserialisation).
4. `AuditRecord` (core) SHALL expose `Before`/`After` as `ReadOnlyMemory<byte>?` and a method `Changes(AuditDiffOptions? options = null)` returning `AuditDiff.CompareUtf8(Before, After, options)`. It SHALL NOT compute the diff unless asked (Q1).
5. WHEN stored bytes fail `CompareUtf8` validation THEN `ArgumentException` from core SHALL propagate.
6. Returned bytes are `jsonb` normalised output (key order and whitespace differ from written bytes). XML docs SHALL state it. Diff results SHALL be unaffected.

### Requirement 10: Ordering guarantee documented

**User Story:** As adopter, I want the order and its limits stated, so that I do not assume commit order.

#### Acceptance Criteria

1. XML docs on the reader SHALL state rows are ordered by app clock `created_at` stamped at write, then `id`, not commit order.
2. XML docs SHALL state that a transaction committing after a page is read may hold rows whose `(created_at, id)` lies before the cursor, and paging forward will not return them.
3. XML docs SHALL state that rows of one write call share `created_at` and order by `id`.

### Requirement 11: Integration tests

**User Story:** As maintainer, I want each read proven on real PostgreSQL, so that paging, prefix and index use cannot regress silently.

#### Acceptance Criteria

1. Tests SHALL run on `postgres:17.11` via the existing assembly fixture, apply DDL only through `AuditTrailSchema.Scripts` and the partition helper, and write rows only through `PostgreSqlAuditTrailWriter` with a fake `TimeProvider`.
2. Tests SHALL prove each read (Req 4 to 7) returns exactly the expected rows in both directions, including rows spanning two monthly partitions.
3. Tests SHALL prove cursor round-trip: paging a window to the end with page sizes 1, 2 and > total returns every row once in order. Rows sharing `created_at` page correctly by `id`.
4. Tests SHALL prove tamper handling: flipped byte, truncated, extended, wrong version, non-base64, cursor from another read kind, filter, window, direction or table each throw the named cursor error and send no SQL.
5. Tests SHALL prove window bounds: row at `from` included, row at `to` excluded, `to <= from` rejected, non-UTC offsets compared as instants.
6. Tests SHALL prove prefix edge cases: `order-1` vs `order-10`, prefix equal to an id, nested levels, separator as last byte below/above neighbours (`:` vs `;`), multi-byte separator and prefix, `%`, `_`, `\` literal, prefix ending with separator rejected, other subject type excluded.
7. Tests SHALL prove scope set: duplicates, NULL scope excluded unless opted in, set size limits.
8. Tests SHALL prove absent vs `jsonb 'null'` snapshots read back distinct, and row changes equal `AuditDiff.Compare` on the written snapshots.
9. Tests SHALL prove plans: `EXPLAIN (FORMAT JSON)` of each read, after `ANALYZE` on seeded data, names the P3 index of that read and no sequential scan of a partition. Exact-subject and subject-type plans SHALL have no sort node.
10. Tests SHALL prove Req 2 guards (non-Npgsql connection, closed connection, completed transaction) and that reads inside a caller transaction see that transaction's uncommitted rows.
11. Registration tests MAY run without a container.
12. WHEN CI runs THEN build SHALL pass with `TreatWarningsAsErrors` and XML docs on every public member.

## Non-Functional Requirements

### Code Architecture and Modularity
- One public type per file, `net8.0`.
- Core (`src/Pernix.AuditTrail`, namespace `Pernix.AuditTrail`) gains only the read contract types: `IAuditTrailReader`, `AuditPage` (`IReadOnlyList<AuditRecord> Records`, `string? NextCursor`), `AuditRecord`, `AuditReadDirection`, `AuditTimeWindow`. `AuditTimeWindow` moves to core because the interface signature needs it (consequence of the Q8 ruling). No SQL, no cursor layout, no Npgsql, no new core dependency.
- `Pernix.AuditTrail.PostgreSql` (namespace `Pernix.AuditTrail.PostgreSql`) gains `PostgreSqlAuditTrailReader`, the cursor codec (internal), the named cursor error and the reader registrations.
- Allowed files: `src/Pernix.AuditTrail` (read contract types only), `src/Pernix.AuditTrail.PostgreSql`, their test projects, this spec folder. P5 runs in parallel and does not touch core.
- Dependencies unchanged: core, Npgsql `8.0.3` floor, DI abstractions `8.0.0` floor. No new package. No `Directory.Packages.props` change.
- Reuse P3 internals (`AuditTable`, `AuditColumns`, connection/transaction guards) instead of copies.
- AOT and trim analyzers clean. No reflection.

### Performance
- SQL text fixed, built once per reader, positional typed parameters. No explicit `Prepare()` (ADR 0001 clarification).
- Exact-subject and subject-type reads: cost proportional to page size (index range scan, no sort).
- Scope-set read: cost proportional to set size × page size.
- Prefix read: cost proportional to matching rows in window (top-N sort, Q4).
- Per row: one byte buffer per present snapshot. No snapshot copy beyond Npgsql's read, no transcode, no LINQ.
- Diff computed only on demand.

### Security
- All values sent as parameters. Table text enters SQL only after `AuditTable` validation.
- Error messages name parameter, index or state, never subject ids, prefixes, scopes, cursor contents or snapshot content (Principle 6).
- XML docs state the reader performs no authorization (NG6) and the cursor is not an access token.

### Reliability
- Reads have no side effects. No retry, no fallback, no caching.
- Cursor validation completes before any database contact.

### Usability
- Every public member has XML docs stating guards, exceptions, ordering guarantee and transaction ownership.

## Open questions

All resolved by Pernix Architect rulings, 2026-12-08.

1. [x] **Q1 public API shape.** Ruling: accept recommendation. Sealed `PostgreSqlAuditTrailReader` implementing `IAuditTrailReader`, four methods, `DbConnection`/`DbTransaction` guarded to Npgsql, interface registered as singleton plus keyed variant. Folded into Req 1, 2, 9.
2. [x] **Q2 direction default.** Ruling: accept recommendation. Required `AuditReadDirection { NewestFirst, OldestFirst }`, no default. Folded into Req 3.
3. [x] **Q3 limits.** Ruling: accept recommendation. Page size 1..1000, scope set 1..100, fixed constants. Folded into Req 3, 7.
4. [x] **Q4 prefix-read cost.** Ruling: accept recommendation (O1, no `V003`). Addition: reader XML docs state that a prefix read sorts every match in the window, and a narrow window keeps it cheap because partition pruning applies. Folded into Req 6.
5. [x] **Q5 prefix semantics and separator.** Ruling: accept recommendation (O1). Folded into Req 6.
6. [x] **Q6 NULL scope in scope-set reads.** Ruling: accept recommendation. Required `bool includeUnscoped`, no default. Folded into Req 7.
7. [x] **Q7 cursor integrity.** Ruling: accept recommendation (O1). Versioned binary payload with query hash and checksum, base64url, no secret. Folded into Req 8.
8. [x] **Q8 read types in core vs PostgreSql.** Ruling (changed): "IAuditTrailReader, AuditPage, AuditRecord and the direction enum live in core (Pernix.AuditTrail, next to IAuditTrailWriter); AuditPage.NextCursor is an opaque string in core. Cursor format, its validation, the named cursor error and PostgreSqlAuditTrailReader stay in Pernix.AuditTrail.PostgreSql; core never learns the cursor layout. You may edit core for these types only (P5 runs in parallel but does not touch core)." Consequence: `AuditTimeWindow` also lives in core. Supersedes core-package NG6 for the reader contract. Folded into NG8, Req 8, Code Architecture.

## Links

- Direction: `pernix-architecture/blocks/audit-trail.md` points 5, 8, "Does not own"
- Principles: `pernix-architecture/PRINCIPLES.md` 2, 4, 6
- ADRs: `pernix-architecture/adr/0001-transactional-row-writer-pattern.md` (clarification on prepared text), `docs/adr/0001-repository-layout-and-release-unit.md`
- Specs: `docs/specs/2026-12-08-core-package/` (NG6, superseded for the reader contract; `CompareUtf8`), `docs/specs/2026-12-08-postgresql-writer/` (NG1, NG9, Q6, Req 7 AC6)
- Background: generic audit trail blueprint §10
