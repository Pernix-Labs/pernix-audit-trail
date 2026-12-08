---
status: approved
createdAt: 2026-12-08T20:56:29Z
updatedAt: 2026-12-08T21:00:50Z
approvedAt: 2026-12-08T21:00:50Z
---

# Requirements: PostgreSQL writer and schema scripts (Pernix.AuditTrail.PostgreSql, write side)

**Spec ID:** 2026-12-08-postgresql-writer
**Author:** Architect (Orca task task_6334ede92cbe)

## Introduction

P3 of Pernix.AuditTrail v1. Fills write side of `src/Pernix.AuditTrail.PostgreSql` (empty scaffold, Npgsql `8.0.3` + DI abstractions `8.0.0` floors, ADR 0001 D3). Ships: `PostgreSqlAuditTrailWriter` implementing core `IAuditTrailWriter`, DI registration, DDL as text (`AuditTrailSchema.Scripts(table, namePrefix)`), partition helper, partition headroom function, privileges script, optional immutability trigger script, Testcontainers tests. Minimum PostgreSQL 13 (Q1). One PR to `main`.

Current state:
- Core merged (#3): `AuditEntry`, `AuditSubject`, `AuditActor`, `AuditSnapshot` (`Utf8Json` as `ReadOnlyMemory<byte>`), `IAuditTrailWriter` (4 members: `AppendAsync(DbTransaction, entry|list)`, `AppendEnlistedAsync(DbConnection, entry|list)`). Entry carries no `created_at` (core Q1). Core applies no `jsonb` rule (core Req 2 AC3b).
- `tests/Pernix.AuditTrail.PostgreSql.Integration.Tests`: `net10.0`, xunit v3, `postgres:17.11` assembly fixture, only `ScaffoldTests.cs`.

## Alignment with Product Vision

Implements `pernix-architecture/blocks/audit-trail.md` direction points 1 (write path), 2 (storage), 3 (row), 6 (integrity), 9 (allocation-conscious write), and leaves the point 7 path open. Write contract per `pernix-architecture/adr/0001-transactional-row-writer-pattern.md` points 1 (ADO.NET and enlisted paths), 2, 3, 4, 5, 6. Pattern copied from `pernix-outbox-relay/client/src/Pernix.OutboxRelay.Client.PostgreSql` (`PostgreSqlOutboxPublisher`, `PostgreSqlOutboxSchema`, `OutboxTable`, DI extensions), never referenced. Fixes blueprint §10 limits: retention via monthly partitions, whole-type index, scope index, separator-aware prefix, TRUNCATE blocked.

## Goals

- **G1.** `PostgreSqlAuditTrailWriter` implements all four `IAuditTrailWriter` members per ADR 0001 points 2, 3, 4, 6.
- **G2.** Every write either inserts all rows in caller's transaction or throws a named error before sending anything for guard failures. No autocommit path, no enlist call.
- **G3.** `AuditTrailSchema.Scripts(table, namePrefix)` returns versioned `Vnnn__name` scripts rendered for adopter table and prefix: `id` sequence, monthly-partitioned table, P4 read indexes, partition helper, partition headroom function. Package never executes DDL.
- **G4.** Privileges script and optional immutability trigger script ship as text. App role ends with INSERT + SELECT only. Trigger rejects UPDATE, DELETE, TRUNCATE.
- **G5.** Trigger design admits a sanctioned P6 redaction path without disabling the trigger ad hoc. Path named in design.md, not built.
- **G6.** DI registration with DI abstractions only.
- **G7.** Integration tests on real PostgreSQL prove each criterion below. `ScaffoldTests.cs` removed from PostgreSql test project.

## Non-goals

- **NG1.** Query service, keyset paging, cursor, read model. P4. Architect ruling carried to P4: reader builds `AuditChange` from `jsonb` bytes via `CompareUtf8`, never materialising objects. P3 indexes only.
- **NG2.** EF Core queue, interceptor, `AppendAsync(DbContext, …)`. P5. ADR 0001 point 1 EF entry points not built here.
- **NG3.** Redaction implementation. P6. P3 only keeps the path open (G5).
- **NG4.** Benchmark project and recorded baseline, docs recipes (EF migrations, DbUp, Flyway guide, README guarantees). P7.
- **NG5.** Retention scheduling, partition dropping. Adopter-owned (direction "Does not own").
- **NG6.** Tamper evidence. v1 non-goal.
- **NG7.** Running DDL, creating roles, creating schemas. Principle 2: adopter applies text.
- **NG8.** Wrapping, retrying or logging database errors. Same as outbox publisher. One exception (Q2): an insert that finds no partition for its `created_at` is translated to a named writer error (Req 8 AC5). Every other provider error propagates unwrapped.
- **NG9.** Subject-id separator definition and prefix-query semantics. P4 owns the read. P3 ships only `COLLATE "C"` columns and the exact-subject index, which serve a byte-range prefix scan within `subject_type` (Q6).

## Requirements

### Requirement 1: Writer construction and table text

**User Story:** As adopter, I want the writer bound to one validated table at construction, so that a bad table name fails at startup, not at first write.

#### Acceptance Criteria

1. WHEN writer constructed THEN writer SHALL take a validated table value (`name` or `schema.name`, each part `[A-Za-z_][A-Za-z0-9_]*`, ≤ 63 bytes, not a PostgreSQL R/T reserved keyword) and a `TimeProvider`.
2. IF table value is default or text invalid THEN construction SHALL throw `ArgumentException` naming the parameter.
3. IF `TimeProvider` null THEN construction SHALL throw `ArgumentNullException`.
4. WHEN writer constructed THEN writer SHALL build all INSERT SQL text once and SHALL NOT build SQL per call.
5. Writer SHALL hold no mutable state after construction and SHALL be safe for concurrent use across transactions.

### Requirement 2: Append in a `DbTransaction`

**User Story:** As ADO.NET/Dapper adopter, I want to append audit rows in my open transaction, so that the audit row commits or rolls back with the business write.

#### Acceptance Criteria

1. WHEN `AppendAsync(transaction, entry)` called THEN writer SHALL insert one row on `transaction.Connection` in `transaction` with one prepared-shape `NpgsqlCommand` using positional typed parameters.
2. WHEN `AppendAsync(transaction, entries)` called with N > 0 entries THEN writer SHALL insert N rows as one `NpgsqlBatch` in one round trip, row `id` ascending in list order.
3. WHEN entries list empty THEN writer SHALL return without contacting database, after null and transaction guards pass.
4. Writer SHALL NOT commit, roll back, dispose or begin any transaction, and SHALL NOT call `EnlistTransaction`.
5. IF `transaction` or `entry` or `entries` null THEN writer SHALL throw `ArgumentNullException` naming the parameter.
6. IF any list element null THEN writer SHALL throw `ArgumentException` naming the parameter and index, before sending anything.
7. IF `transaction` is not `NpgsqlTransaction` THEN writer SHALL throw `InvalidOperationException` naming the type, not the value.
8. IF transaction already committed or rolled back THEN writer SHALL throw `InvalidOperationException` and SHALL NOT insert (closes Npgsql 8.x autocommit-after-completion gap, copied from outbox `ConnectionOf`).
9. WHEN `ct` cancelled before send THEN writer SHALL throw `OperationCanceledException` and send nothing.
10. WHEN database rejects the insert THEN writer SHALL let the provider exception propagate unwrapped, except the missing-partition failure, which SHALL surface as the named writer error of Req 8 AC5 with the provider exception as `InnerException`.

### Requirement 3: Append in an ambient `TransactionScope`

**User Story:** As `TransactionScope` adopter, I want to append on my enlisted connection, so that audit and business writes share one ambient transaction.

#### Acceptance Criteria

1. WHEN `AppendEnlistedAsync(connection, entry|entries)` called THEN writer SHALL insert on `connection` without a `DbTransaction` argument, list form as one `NpgsqlBatch`.
2. IF `Transaction.Current` null THEN writer SHALL throw `InvalidOperationException` naming the `DbTransaction` overload as the alternative, and send nothing.
3. IF `connection` is not `NpgsqlConnection` THEN writer SHALL throw `InvalidOperationException`.
4. IF `connection.State` is not `Open` THEN writer SHALL throw `InvalidOperationException`.
5. Writer SHALL NOT call `EnlistTransaction` and SHALL NOT open the connection.
6. Req 2 AC3, AC5, AC6, AC9, AC10 SHALL apply to both enlisted overloads.

### Requirement 4: Row mapping and `created_at`

**User Story:** As reader of history, I want every entry field in its own column and a timestamp from the app clock, so that reads filter by column and order by app time.

#### Acceptance Criteria

1. WHEN row inserted THEN writer SHALL write columns `subject_type`, `subject_id`, `action`, `actor_id`, `actor_type`, `on_behalf_of`, `scope`, `correlation_id`, `source`, `state_schema`, `description`, `comment`, `before`, `after`, `created_at` from the entry, null entry fields as SQL `NULL`.
2. WHEN snapshot slot absent THEN column SHALL be SQL `NULL`. WHEN snapshot holds JSON `null` THEN column SHALL be `jsonb` `'null'`. The two SHALL stay distinct on read (core Req 2 AC7).
3. WHEN snapshot written THEN writer SHALL send `AuditSnapshot.Utf8Json` bytes as `jsonb` without re-serializing.
4. WHEN any append method called THEN writer SHALL read `TimeProvider.GetUtcNow()` once per call, before sending, and stamp every row of that call with that value. List rows therefore share `created_at` and order by `id` within it.
5. Writer SHALL NOT rely on a database default or `now()` for `created_at`.
6. Writer SHALL NOT read rows back (no `RETURNING`).

### Requirement 5: NUL guard (Architect ruling, Q5)

**User Story:** As adopter, I want a value PostgreSQL cannot store (NUL in `jsonb` or `text`) rejected before the insert with a named error, so that the failure names the entry and column instead of surfacing as a server error.

#### Acceptance Criteria

1. IF `before` or `after` snapshot contains a JSON string or member name holding escape `\u0000` THEN writer SHALL throw the named NUL exception before sending any row of that call.
2. IF any string field written to a `text` column (`subject_type`, `subject_id`, `action`, `actor_id`, `actor_type`, `on_behalf_of`, `scope`, `correlation_id`, `source`, `state_schema`, `description`, `comment`) contains U+0000 THEN writer SHALL throw the same named NUL exception before sending any row of that call.
3. WHEN guard throws THEN message SHALL name the column or slot, the list index for list overloads, and the offset of the NUL (byte offset in snapshot UTF-8, char offset in a string field), never field values or snapshot content (Principle 6).
4. WHEN snapshot bytes contain `\\u0000` (escaped backslash followed by text `u0000`) THEN guard SHALL NOT reject.
5. WHEN guard throws for one entry of a list THEN writer SHALL send no row of that list.
6. Guard SHALL run without allocation on values that pass.

### Requirement 6: DI registration

**User Story:** As adopter, I want one call to register the writer for a table, so that `IAuditTrailWriter` resolves with the app clock.

#### Acceptance Criteria

1. WHEN adopter calls registration with table text THEN package SHALL parse the text at registration and register one `PostgreSqlAuditTrailWriter` as singleton `IAuditTrailWriter`.
2. IF table text invalid THEN registration SHALL throw `ArgumentException` at call time.
3. WHEN writer resolved THEN it SHALL use the `TimeProvider` registered in the container, else `TimeProvider.System`.
4. WHEN adopter registers keyed THEN package SHALL register keyed singleton `IAuditTrailWriter` under the key. IF key null THEN SHALL throw `ArgumentNullException`.
5. Registration SHALL use only `Microsoft.Extensions.DependencyInjection.Abstractions` APIs.

### Requirement 7: Schema scripts

**User Story:** As adopter, I want the DDL as versioned text for my table and prefix, so that my migration tool applies it and I own the schema.

#### Acceptance Criteria

1. WHEN `AuditTrailSchema.Scripts(table, namePrefix)` called THEN package SHALL return the mandatory scripts (sequence, table, indexes, partition helper, headroom function) `V001` to `V<Version>` in version order, each with `Version`, `Name` (`Vnnn__name`) and `Sql` rendered for `table` and `namePrefix`. New list per call. Privileges (Req 9) and immutability (Req 10) scripts come from separate accessors, not from `Scripts` (Q3).
2. WHEN `namePrefix` omitted THEN prefix SHALL default to table name without schema.
3. IF prefix outside `[A-Za-z_][A-Za-z0-9_]*`, or prefix plus longest shipped name suffix exceeds 63 bytes THEN package SHALL throw `ArgumentException` naming `namePrefix`, never truncate.
4. Package SHALL expose `AuditTrailSchema.Version` as a property (highest script number).
5. WHEN `V001` applied THEN database SHALL hold a table partitioned `BY RANGE (created_at)` with PK `(created_at, id)`, columns per Req 4 AC1 plus `id` as `bigint NOT NULL` defaulting to `nextval` of a sequence named from `namePrefix` (Q1), `before`/`after` as `jsonb`, `created_at` `timestamptz NOT NULL`, `subject_type`/`subject_id`/`action`/`actor_id`/`state_schema` `NOT NULL`, `subject_type` and `subject_id` declared `COLLATE "C"` (Q6).
6. WHEN `V001` applied THEN database SHALL hold indexes serving P4 reads, each ending `(created_at, id)`:
   - exact subject and subject-id prefix: one `(subject_type, subject_id, created_at, id)` index on the `COLLATE "C"` columns. Prefix reads always carry `subject_type` and run as a byte-order range scan on `subject_id`. No separate prefix or `text_pattern_ops` index. Separator-aware query left to P4;
   - subject type: `(subject_type, created_at, id)`;
   - scope set: `(scope, created_at, id)`;
   - time window and global order: PK.
7. Sequence, index, constraint, trigger and function names SHALL start with `namePrefix` and fall under the 63-byte rule of AC3.
8. Package SHALL return text only and SHALL NOT execute SQL.
9. Scripts SHALL be embedded resources with one source file per script. A later additive script ships as a new `Vnnn` in a minor version, destructive in a major (ADR 0001 point 5).
10. IF `table` default THEN package SHALL throw `ArgumentException`.

### Requirement 8: Partitions

**User Story:** As adopter, I want a sanctioned way to create monthly partitions ahead of time, so that inserts route without me hand-writing partition DDL.

#### Acceptance Criteria

1. Scripts SHALL ship a partition helper function taking N (months ahead) that creates the monthly partitions for the current UTC month plus the next N months, each bounded `[first day of month 00:00 UTC, first day of next month 00:00 UTC)` and named from the prefix and `yyyy_MM`.
2. WHEN helper run and some or all of those months already have a partition THEN it SHALL create only the missing ones and leave existing partitions unchanged (idempotent).
3. Scripts SHALL ship a read-only headroom function returning how many consecutive future months after the current UTC month have a partition, for adopter alerting. It SHALL change nothing.
4. Scripts SHALL ship no default partition (Q2).
5. IF no partition covers `created_at` THEN insert SHALL fail, writer SHALL throw a named writer error stating that partitions must be created, with the provider exception as `InnerException`, and the caller's transaction SHALL not commit the business write (fail closed). The message SHALL NOT contain field values.
6. WHEN row inserted with `created_at` in a month that has a partition THEN row SHALL land in that partition.
7. WHEN helper creates a partition AND immutability trigger installed THEN partition SHALL also block UPDATE, DELETE, TRUNCATE (Req 10).
8. Package SHALL NOT call the helper, and SHALL NOT schedule partition creation or dropping. Adopter migrations or scheduler call the helper. XML docs SHALL name the outage risk of missing partitions and point to the headroom function.

### Requirement 9: Privileges script

**User Story:** As DBA, I want a privileges script, so that the app role can append and read but never change history.

#### Acceptance Criteria

1. Package SHALL ship a privileges script, from an accessor taking the app role (Q3), granting the app role `INSERT` and `SELECT` on the audit table, `USAGE` on the schema, and `USAGE` on the `id` sequence (Q1).
2. Script SHALL grant no `UPDATE`, `DELETE`, `TRUNCATE`, `REFERENCES`, `TRIGGER` on table or partitions.
3. WHEN app role attempts `UPDATE`, `DELETE` or `TRUNCATE` on table or any partition THEN database SHALL reject with insufficient privilege.
4. IF app role name is not a valid identifier THEN package SHALL throw `ArgumentException` naming the parameter. Role name enters SQL only after validation.

### Requirement 10: Optional immutability trigger script

**User Story:** As adopter wanting defense beyond privileges, I want an opt-in trigger, so that even roles with UPDATE/DELETE/TRUNCATE cannot change history.

#### Acceptance Criteria

1. Package SHALL ship the trigger from a separate accessor as its own versioned `Vnnn` sequence, opt-in and not returned by `Scripts` (Q3).
2. WHEN trigger installed AND any role runs `UPDATE` or `DELETE` on a row (via parent or partition) THEN database SHALL raise a named error and change nothing.
3. WHEN trigger installed AND any role runs `TRUNCATE` on parent or any partition THEN database SHALL raise a named error and change nothing.
4. WHEN trigger installed THEN `INSERT` SHALL succeed unchanged.
5. Trigger SHALL NOT block `DROP` or `DETACH` of a partition (retention path, blueprint §10).
6. Trigger function SHALL reject all UPDATE and DELETE in P3, and SHALL be a separately named function from the trigger, with name and signature fixed so P6 replaces it additively through `CREATE OR REPLACE FUNCTION` in a new `Vnnn`, without `ALTER TABLE … DISABLE TRIGGER`, `session_replication_role` change, or trigger drop. The P6 path admits UPDATE of `before`/`after` only inside a `SECURITY DEFINER` redaction function owned by a redaction role that SHALL NOT be the app role, and records the redaction as a new row. design.md SHALL name the function and signature (Q4).

### Requirement 11: Committed scripts equal package scripts

**User Story:** As maintainer, I want a test that fails when committed rendered scripts drift from package scripts, so that docs and adopters see the real DDL.

#### Acceptance Criteria

1. Repo SHALL commit scripts rendered for one reference table and prefix, and a test SHALL assert each equals the package output byte for byte, as `pernix-outbox-relay` `FlywaySnippetTests`.
2. WHEN one byte of a committed file changes THEN test SHALL fail naming the file.
3. WHEN package ships a script with no committed file THEN test SHALL fail.

### Requirement 12: Integration tests

**User Story:** As maintainer, I want each write path, guard and DDL rule proven on real PostgreSQL, so that the fail-closed guarantee cannot regress silently.

#### Acceptance Criteria

1. Tests SHALL run on `postgres:17.11` via existing Testcontainers assembly fixture and apply DDL only through `AuditTrailSchema.Scripts`, partition helper, privileges and trigger scripts.
2. Tests SHALL prove: audit insert failure rolls back the business write in the same transaction (both `DbTransaction` and `TransactionScope` paths).
3. Tests SHALL prove each AC of Requirements 1 to 5, 7 to 10 that touches the database or a guard, including: each of 4 write paths, every guard, `\u0000` rejection in snapshots, `\\u0000` acceptance, NUL rejection in a `text` column, absent vs `null` snapshot, single `created_at` per call from a fake `TimeProvider`, list id order.
4. Tests SHALL prove partitions: rows land in the partition of their `created_at` month; an uncovered month throws the named missing-partition error with the provider exception as `InnerException` and rolls back the business write; the helper creates current month plus N and a second run with the same or smaller N changes nothing; the headroom function returns the count of future months covered, including after the helper runs.
5. Tests SHALL prove trigger rejects UPDATE, DELETE, TRUNCATE on parent and partition, and app role (created in test) can INSERT (sequence `USAGE` suffices) and cannot UPDATE, DELETE or TRUNCATE without the trigger.
6. Req 6 and Req 7 AC1 to AC4, AC10 MAY be tested without a container.
7. WHEN CI runs THEN build SHALL pass with `TreatWarningsAsErrors` and XML docs on every public member.

## Non-Functional Requirements

### Code Architecture and Modularity
- One public type per file. Namespace `Pernix.AuditTrail.PostgreSql`.
- Dependencies: `Pernix.AuditTrail`, Npgsql, DI abstractions only. No new package reference.
- Copied from outbox client, never referenced. No `Pernix.OutboxRelay.*` reference.
- AOT and trim analyzers clean. No reflection.

### Performance
- Hot path: `AppendAsync` / `AppendEnlistedAsync`. No LINQ, no reflection, no per-call SQL build, no snapshot re-serialization or UTF-8 to string transcode where Npgsql `8.0.3` accepts bytes for `jsonb` (design.md records the Npgsql API used and any unavoidable copy).
- NUL guard: single forward pass per value, zero allocation.
- Batch overloads: one round trip.

### Security
- Error messages name parameter, column, slot, index or offset, never field values or snapshot content (Principle 6).
- All values sent as parameters. Table and prefix text enter SQL only after identifier validation.
- Integrity guarantee stated in XML docs: append-only for the app role, not tamper-evident against the owner.

### Reliability
- Same transaction, fail closed is the only write mode. No fallback, no retry, no buffering.
- Guards run before any send, so a guard failure leaves the caller's transaction untouched.

### Usability
- Every public member has XML docs stating guards, exceptions, write-order and transaction ownership.

## Open questions

1. [x] **Q1 `id` generation and minimum PostgreSQL.** Identity on a partitioned table needs PostgreSQL 17. O1: `bigint GENERATED ALWAYS AS IDENTITY`, minimum PG 17, no sequence grant. O2 (recommended): `bigint` from a prefixed sequence default, minimum PG 13 (outbox floor), privileges script grants `USAGE` on the sequence. O3: app-generated UUIDv7 `uuid`, any PG, no grant, larger index. Storage-model point: Architect.
   **Ruling: O2.** Prefixed sequence default. Sequence and default follow the name-prefix and 63-byte rules. Privileges script grants `USAGE` on the sequence. Applied: Introduction, G3, Req 7 AC5, AC7, Req 9 AC1, Req 12 AC5.
2. [x] **Q2 default partition.** O1 (recommended): none. Missing month fails insert and rolls back the business write (fail closed, Req 8 AC5). Outage risk named in XML docs. O2: ship a default partition so writes never fail on routing, at the cost of row moves when the month partition is later created.
   **Ruling: O1**, plus: (a) helper is idempotent and creates current month plus N months ahead (N a parameter); (b) read-only headroom function returns how many future months exist; (c) missing-partition write surfaces as a named writer error saying to create partitions, not a raw PostgreSQL error. Library never calls the helper. Applied: NG8, Req 2 AC10, Req 8, Req 9 AC1, Req 12 AC4.
3. [x] **Q3 shape of optional and parameterized scripts.** `Scripts(table, namePrefix)` takes no role and returns a mandatory sequence. Privileges need a role name, and the trigger is opt-in but versioned (P6 replaces its function). O1 (recommended): `Scripts` returns mandatory table, indexes and partition helper. Separate accessors return the privileges script (takes app role) and the immutability scripts (own versioned sequence). O2: one `Scripts` with options parameter. Public API shape: Architect.
   **Ruling: O1.** Applied: Req 7 AC1, Req 9 AC1, Req 10 AC1.
4. [x] **Q4 redaction path left by the trigger.** O1 (recommended): trigger function rejects all UPDATE/DELETE now. P6 ships an additive `Vnnn` that replaces the trigger function to admit UPDATE of `before`/`after` only inside a `SECURITY DEFINER` redaction function owned by a non-app role, and records the redaction as a new row. P3 keeps the trigger function separately named so the replace is additive. O2: P3 already ships the hook (trigger function admits UPDATE when the redaction function's marker is set). Direction point 7: Architect.
   **Ruling: O1.** Redaction role is never the app role. P3 trigger function name and signature stay stable so P6 replaces it additively. Applied: Req 10 AC6.
5. [x] **Q5 `\u0000` in text columns.** Ruling covers snapshots. PostgreSQL `text` also rejects NUL (`22021` at insert). O1 (recommended): extend the guard to every string column with the same named error. O2: snapshots only, text NUL fails as a provider error.
   **Ruling: O1.** Same named NUL error for all string columns. Applied: Req 5, Req 12 AC3, NFR Security and Performance.
6. [x] **Q6 subject-id prefix scope.** Req 7 AC6 assumes prefix reads always carry `subject_type`. Confirm, or P3 adds an index on `subject_id` alone.
   **Ruling:** Prefix reads always carry `subject_type`. `subject_type` and `subject_id` declared `COLLATE "C"` (opaque, byte-wise) instead of a `text_pattern_ops` index. One `(subject_type, subject_id, created_at, id)` index serves exact and prefix reads. Applied: NG9, Req 7 AC5, AC6.

## Links

- Direction: `pernix-architecture/blocks/audit-trail.md` points 1, 2, 3, 6, 7, 9
- ADRs: `pernix-architecture/adr/0001-transactional-row-writer-pattern.md`, `docs/adr/0001-repository-layout-and-release-unit.md`
- Principles: `pernix-architecture/PRINCIPLES.md` 2, 3, 4, 5, 6
- Core spec: `docs/specs/2026-12-08-core-package/`
- Pattern reference: `pernix-outbox-relay/client/src/Pernix.OutboxRelay.Client.PostgreSql`, `pernix-outbox-relay/docs/client-packages.md`, `pernix-outbox-relay/client/tests/Pernix.OutboxRelay.Client.Docs.Unit.Tests/FlywaySnippetTests.cs`
- Background: generic audit trail blueprint §10
