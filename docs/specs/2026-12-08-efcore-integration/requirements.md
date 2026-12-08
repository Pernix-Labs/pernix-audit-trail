---
status: pending-review
createdAt: 2026-12-08T21:51:12Z
updatedAt: 2026-12-08T22:10:45Z
approvedAt: 2026-12-08T21:55:24Z
---

# Requirements: EF Core integration (Pernix.AuditTrail.EntityFrameworkCore)

**Spec ID:** 2026-12-08-efcore-integration
**Author:** Architect (Orca task task_32161f9c0040)

## Introduction

P5 of Pernix.AuditTrail v1. Fills `src/Pernix.AuditTrail.EntityFrameworkCore` (empty scaffold, refs core + `Microsoft.EntityFrameworkCore.Relational` `8.0.10` floor, transitive pinning off, ADR 0001 D3). Ships: `AppendAsync(DbContext, …)` overloads on core `IAuditTrailWriter`, per-context commit-time queue (`Enqueue`), `SaveChanges`/transaction interceptor that writes the queue at commit in the context's transaction, fail-closed guards, `DbContextOptionsBuilder` and DI registration, Testcontainers tests. One PR to `main`.

Current state:
- Core merged (#3): `AuditEntry`, `AuditSnapshot`, `IAuditTrailWriter` (4 members: `AppendAsync(DbTransaction, entry|list)`, `AppendEnlistedAsync(DbConnection, entry|list)`). No table property, no sync members.
- PostgreSql writer merged (#4): `PostgreSqlAuditTrailWriter : IAuditTrailWriter`, `AddPostgreSqlAuditTrailWriter`, `AuditTrailSchema`, named errors `AuditNulCharacterException`, `AuditPartitionMissingException`. Stamps `created_at` once per append call.
- `tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests`: `net10.0`, xunit v3, `postgres:17.11` assembly fixture, refs `Npgsql`, `Npgsql.EntityFrameworkCore.PostgreSQL`, `Testcontainers.PostgreSql`, only `ScaffoldTests.cs`.

Writer source: EF package writes only through core `IAuditTrailWriter` (adopter passes the instance, normally `PostgreSqlAuditTrailWriter` from DI). Principle 3: no reference to `Pernix.AuditTrail.PostgreSql` from the package. ADR 0001 "own copy" option not needed: core interface already carries `DbTransaction` overloads.

## Alignment with Product Vision

Implements `pernix-architecture/blocks/audit-trail.md` direction point 1 (write path, never stage through adopter's EF model, same transaction + fail closed only) and the EF row of its package table. Write contract per `pernix-architecture/adr/0001-transactional-row-writer-pattern.md` points 1 (EF entry points), 2, 4, 6. Pattern copied from `pernix-outbox-relay/client/src/Pernix.OutboxRelay.Client.EntityFrameworkCore` (`UseOutbox`, `OutboxInterceptor`, `OutboxQueue`, `OutboxQueueFacade`, `PublishAsync(DbContext, …)`, `OutboxErrors`, discard Warning) and `docs/client-packages.md` sections "EF Core: explicit transaction", "EF Core queue", "Errors", "Discard Warning". Copied, never referenced. Blueprint §11 item 4 (shared unit of work, rollback test) covered by the queue and Req 9.

## Goals

- **G1.** `AppendAsync(DbContext, entry|entries)` writes through `IAuditTrailWriter` in `context.Database.CurrentTransaction`, or throws a named error and writes nothing.
- **G2.** `Enqueue` on a `DbContext` holds entries per context instance, no round trip, and the interceptor writes them with one `IAuditTrailWriter` list call at `CommitAsync` of the context's EF transaction, inside that transaction.
- **G3.** Every guard of ADR 0001 point 4 that EF can observe fails closed with a named error: no queued entry is ever written in a separate transaction or autocommitted, and no EF-visible commit succeeds while it would drop queued entries.
- **G4.** `DbContextOptionsBuilder` registration (`UseAuditTrail`) and a DI facade for scoped contexts. Works with `AddDbContext`, `AddDbContextPool`, `AddDbContextFactory`, `AddPooledDbContextFactory`.
- **G5.** Package references only `Pernix.AuditTrail` and `Microsoft.EntityFrameworkCore.Relational`. Adds nothing to the adopter's EF model.
- **G6.** Integration tests on real PostgreSQL prove each criterion below. `ScaffoldTests.cs` removed.

## Non-goals

- **NG1.** Automatic entity change capture, `ChangeTracker` helper. Audit.NET's job. Direction allows a later opt-in package, not this spec.
- **NG2.** Query service, reads. P4 (sibling run).
- **NG3.** Redaction. P6.
- **NG4.** Benchmarks, recorded baseline, docs recipes (EF guide, error table, recipe for `UseAuditTrail` next to the outbox relay's `UseOutbox` in one context). P7.
- **NG5.** EF Relational floor test project (outbox `EntityFrameworkCore.Floor.Integration.Tests` equivalent). New test project needs `.slnx` and props changes (shared files). P7 owns the floor matrix (P3 D13).
- **NG6.** `TransactionScope` overload on `DbContext`. EF has no current transaction inside a scope. Adopter calls core `AppendEnlistedAsync(context.Database.GetDbConnection(), …)`, same as outbox.
- **NG7.** Keyed queue facade. Outbox keyed facade exists for routes. Audit has no routes. Keyed writers compose through `UseAuditTrail(sp.GetRequiredKeyedService<IAuditTrailWriter>(key))`.
- **NG8.** Synchronous write paths. Core `IAuditTrailWriter` is async only. Sync `Commit()` / sync `SaveChanges()` with a non-empty queue throw (Req 5).
- **NG9.** Provider-specific behaviour. Package is provider-neutral. Npgsql only in tests.
- **NG10.** Wrapping, retrying or logging writer or database errors. They propagate unchanged (as P3 NG8).

## Requirements

### Requirement 1: Append in the context's current transaction

**User Story:** As EF adopter with my own transaction, `ExecuteUpdate` or raw SQL, I want to append audit entries in the context's current EF transaction, so that they commit or roll back with my business writes.

#### Acceptance Criteria

1. WHEN `writer.AppendAsync(context, entry, ct)` called AND `context.Database.CurrentTransaction` not null THEN package SHALL call `writer.AppendAsync(CurrentTransaction.GetDbTransaction(), entry, ct)` and return its task.
2. WHEN `writer.AppendAsync(context, entries, ct)` called AND current transaction not null THEN package SHALL call the writer list overload once with `entries` unchanged (no copy).
3. IF `context.Database.CurrentTransaction` null (no EF transaction, including inside a `TransactionScope`) THEN package SHALL throw the named no-transaction error before calling the writer. Message SHALL name `Database.BeginTransactionAsync` and, for a scope, `AppendEnlistedAsync(context.Database.GetDbConnection(), …)`.
4. IF `writer`, `context`, `entry` or `entries` null THEN package SHALL throw `ArgumentNullException` naming the parameter.
5. These overloads SHALL NOT require `UseAuditTrail` and SHALL NEVER enqueue or write queued entries. WHEN the context has a queue THEN they SHALL run the read-only `BypassedCommit` check of Req 4 AC7 before calling the writer (design Q3 ruling).
6. WHEN current transaction came from `Database.UseTransaction` THEN overloads SHALL write in it (the sanctioned path for transactions EF does not commit).
7. Package SHALL NOT begin, commit, roll back, dispose or enlist any transaction, and SHALL NOT open the connection.

### Requirement 2: Enqueue

**User Story:** As EF unit-of-work adopter, I want to queue audit entries on the context without a round trip, so that they are written at commit in the same transaction as my `SaveChanges` writes.

#### Acceptance Criteria

1. WHEN `context.EnqueueAudit(entry)` called on a context configured with `UseAuditTrail` THEN package SHALL append `entry` to that context instance's queue and SHALL NOT contact the database.
2. IF context configured without `UseAuditTrail` THEN package SHALL throw the named no-queue error naming the context type and `UseAuditTrail`, and queue nothing.
3. IF `context` or `entry` null THEN package SHALL throw `ArgumentNullException`.
4. WHEN enqueue called with no current EF transaction AND the context's execution strategy is not retrying THEN package SHALL queue the entry (enqueue-before-begin unit-of-work shape, as outbox). The write still needs a later EF transaction (Req 3, Req 4).
5. IF no current EF transaction AND execution strategy retries on failure THEN package SHALL throw the named retrying-strategy error and queue nothing.
6. IF current transaction came from `Database.UseTransaction` THEN package SHALL throw the named used-transaction error, naming `AppendAsync(DbContext, …)` as the alternative, and queue nothing.
7. Queue SHALL hold entries in enqueue order, keep a reference to each `AuditEntry` (no copy of snapshot bytes), and SHALL NOT stage anything through the adopter's EF model or `ChangeTracker`.
8. Each context instance SHALL have its own queue. Pooled leases SHALL start with an empty queue.

### Requirement 3: Write at commit

**User Story:** As EF adopter, I want queued entries written inside my transaction just before it commits, so that audit rows and business writes are atomic.

#### Acceptance Criteria

1. WHEN `CommitAsync` called on a transaction the context began with `Database.BeginTransaction[Async]` AND queue non-empty THEN interceptor SHALL call `writer.AppendAsync(transaction, queue, ct)` once, in that transaction, before the commit, entries in enqueue order.
2. WHEN that write succeeds THEN interceptor SHALL clear the queue and let the commit proceed.
3. WHEN queue empty THEN commit SHALL proceed with no writer call.
4. WHEN several `SaveChanges` calls run in one EF transaction with enqueues between them THEN all entries SHALL be written by the one call at `CommitAsync`, in enqueue order, and SHALL commit with every business write of that transaction.
5. WHEN `CommitAsync` runs with zero tracked changes (entries only) THEN entries SHALL be written and committed.
6. Rows written at commit SHALL share one `created_at` (writer stamps once per call, P3 Req 4 AC4). XML docs SHALL state `created_at` is commit time, not enqueue time.

### Requirement 4: Fail-closed guards (ADR 0001 point 4)

**User Story:** As adopter, I want every path that would commit business writes without queued entries, or write them outside my transaction, to throw a named error, so that the audit trail never silently misses or detaches a row.

#### Acceptance Criteria

1. IF `SaveChanges[Async]` runs with a non-empty queue AND no current EF transaction (autocommit, or inside a `TransactionScope`) THEN interceptor SHALL throw the named no-transaction-at-save error before any business write, and nothing SHALL be saved.
2. IF `Database.UseTransaction` called while queue non-empty THEN interceptor SHALL throw the named used-transaction error.
3. IF the queue write at `CommitAsync` fails THEN the writer exception SHALL propagate unchanged, the commit SHALL NOT run, the queue SHALL be cleared, and the transaction SHALL be marked poisoned.
4. IF a poisoned transaction is committed again (sync or async) THEN interceptor SHALL throw the named poisoned-transaction error and not commit.
5. Package SHALL NOT write queued entries in a transaction other than the one bound at enqueue, SHALL NOT autocommit them, and SHALL NOT open a transaction to write them.
6. WHEN the bound EF transaction ends without an EF commit or rollback (discarded attempt under a retrying strategy, context disposed or returned to pool, including after a transaction ended outside EF) THEN queue SHALL drop the entries and log Warning `AuditEntriesDiscarded` with count and context type only. Warning SHALL NOT carry a table name, and core `IAuditTrailWriter` SHALL NOT change (Q2).
7. IF queue non-empty AND its bound `DbTransaction` is completed outside EF (`GetDbTransaction().Commit()`, raw SQL `COMMIT`; detected as `DbTransaction.Connection is null`, or reading `DbTransaction.IsolationLevel` throws `InvalidOperationException` or `ObjectDisposedException`) THEN at the context's next EF-visible use (`SaveChanges[Async]`, `EnqueueAudit`, `BeginTransaction[Async]`, `UseTransaction`, `AppendAsync(DbContext, …)`) package SHALL clear the queue and throw `AuditTrailQueueException` with `Reason` `BypassedCommit`, before any SQL is sent. Dispose SHALL NOT throw and SHALL log the AC6 Warning only (Q1).
8. Package cannot raise an error before a commit no EF interceptor sees: business writes of a bypassed commit commit without the queued entries. XML docs SHALL name this residual gap and the AC7 detection, and SHALL point to `AppendAsync(DbContext, …)` for transactions committed outside EF. Cites `pernix-architecture/adr/0001-transactional-row-writer-pattern.md` point 4, section "Clarification (2026-12-08): EF-invisible commits and savepoints" and its "Amendment (2026-12-09): precise limits of the EF clarification" (Q1).
9. Every named error SHALL be raised before any SQL is sent for the failing operation, except AC3 (failure comes from the write itself).
10. Every named error SHALL be a public `sealed class AuditTrailQueueException : InvalidOperationException` with a public `Reason` enum property: `NoQueue` (Req 2 AC2), `NoTransaction` (Req 1 AC3), `NoTransactionAtSave` (AC1), `UsedTransaction` (AC2, Req 2 AC6), `SyncCommit` (Req 5 AC1), `PoisonedTransaction` (AC4), `RetryingStrategyWithoutTransaction` (Req 2 AC5), `UseAuditTrailTwice` (Req 8 AC3), `BypassedCommit` (AC7). Messages SHALL name the fix (API to call), never entry values (Principle 6) (Q3).

### Requirement 5: Synchronous paths

**User Story:** As adopter, I want sync commit with queued entries refused, so that an async-only writer is never blocked on or skipped.

#### Acceptance Criteria

1. IF sync `Commit()` called with a non-empty queue THEN interceptor SHALL throw the named sync-commit error and the transaction SHALL NOT commit.
2. WHEN sync `SaveChanges()` called inside an EF transaction with a non-empty queue THEN it SHALL proceed (entries stay queued for `CommitAsync`).
3. Package SHALL NOT block on async calls (`.Result`, `.Wait()`, `GetAwaiter().GetResult()`).

### Requirement 6: Rollback and reset

**User Story:** As adopter, I want the queue cleared whenever my transaction ends without commit, so that a rolled-back unit of work never leaks entries into the next one.

#### Acceptance Criteria

1. WHEN EF rollback (`Rollback[Async]`, or dispose of an uncommitted EF transaction) THEN queue SHALL be cleared and not written.
2. WHEN context disposed or returned to pool THEN queue SHALL be cleared (Warning per Req 4 AC6 when non-empty).
3. WHEN a new transaction begins after a rollback THEN queue SHALL be empty and unpoisoned.
4. WHEN a savepoint is created in the bound transaction (adopter `CreateSavepoint[Async]` or EF's own per-`SaveChanges` savepoint) THEN interceptor SHALL record the queue length. WHEN the transaction rolls back to that savepoint THEN interceptor SHALL truncate the queue to the recorded length, so entries enqueued after the savepoint are not written. Uses EF Relational interceptor events only, no provider code (Q4).

### Requirement 7: Retrying execution strategy

**User Story:** As adopter with `EnableRetryOnFailure`, I want each attempt to write only its own entries, so that a retry neither loses nor duplicates audit rows.

#### Acceptance Criteria

1. WHEN enqueue runs inside `strategy.ExecuteAsync` after `BeginTransactionAsync` THEN entries SHALL be written at that attempt's `CommitAsync`.
2. WHEN an attempt fails and the strategy retries THEN entries of the failed attempt SHALL be dropped (Warning per Req 4 AC6) and the retry SHALL write only entries it enqueues.
3. Req 2 AC5 SHALL apply to enqueue outside the operation or before `BeginTransactionAsync`.

### Requirement 8: Registration

**User Story:** As adopter, I want one options line and one DI line, so that every context instance gets its queue and interceptor bound to my writer.

#### Acceptance Criteria

1. WHEN `optionsBuilder.UseAuditTrail(writer)` called THEN package SHALL add an options extension that registers a scoped per-context queue in EF's internal service provider (resettable for pooling) and add one interceptor bound to `writer`. Generic `DbContextOptionsBuilder<TContext>` overload SHALL return the typed builder.
2. IF `builder` or `writer` null THEN `ArgumentNullException`.
3. IF `UseAuditTrail` already called on the builder THEN package SHALL throw the named twice error.
4. WHEN `services.AddAuditTrailQueue<TContext>()` called THEN package SHALL `TryAdd` a scoped `IAuditTrailQueue<TContext>` whose `Enqueue(entry)` calls `EnqueueAudit` on the scope's `TContext`. IF `services` null THEN `ArgumentNullException`.
5. Registration SHALL use only APIs available through EF Core Relational's dependency graph. No new package reference.
6. Options extension SHALL not change EF's model, conventions, or the provider's services, and SHALL share EF's internal service provider across contexts with the same configuration (no per-writer provider rebuild).

### Requirement 9: Integration tests

**User Story:** As maintainer, I want each path and guard proven on real PostgreSQL through EF, so that the fail-closed guarantee cannot regress silently.

#### Acceptance Criteria

1. Tests SHALL run on `postgres:17.11` via the existing assembly fixture, with Npgsql EF provider and `PostgreSqlAuditTrailWriter` (test project `ProjectReference` to `Pernix.AuditTrail.PostgreSql`, tests only), DDL from `AuditTrailSchema.Scripts` and partition helper.
2. Tests SHALL prove an audit failure rolls back the business write, for both `AppendAsync(DbContext, …)` and the queue at `CommitAsync` (e.g. missing partition, NUL guard, or a fault-injecting writer).
3. Tests SHALL prove each guard: Req 1 AC3 (incl. `TransactionScope`), Req 2 AC2, AC5, AC6, Req 4 AC1, AC2, AC3, AC4, Req 4 AC7 (`BypassedCommit` at next EF-visible use after `GetDbTransaction().Commit()`, queue cleared, dispose logs Warning without throwing), Req 4 AC10 (each guard throws `AuditTrailQueueException` with its `Reason`), Req 5 AC1, Req 6 AC4 (rollback to adopter savepoint drops entries enqueued after it and keeps earlier ones), Req 8 AC3.
4. Tests SHALL prove queue cleared on rollback (sync and async, and dispose of uncommitted transaction), and the next transaction on the same context writes only its own entries.
5. Tests SHALL prove multiple `SaveChanges` in one transaction write all entries once, in enqueue order, with all business rows.
6. Tests SHALL prove entries-only commit, pooled lease starts empty, retrying strategy drops failed attempt's entries, `UseTransaction` path via `AppendAsync(DbContext, …)`, no table or entity added to the EF model.
7. Discard Warning SHALL be asserted through a test `ILoggerFactory` (count and context type, no values).
8. WHEN CI runs THEN build SHALL pass with `TreatWarningsAsErrors` and XML docs on every public member.

## Non-Functional Requirements

### Code Architecture and Modularity
- One public type per file. Namespace `Pernix.AuditTrail.EntityFrameworkCore`.
- Dependencies: `Pernix.AuditTrail`, `Microsoft.EntityFrameworkCore.Relational` (floor `8.0.10`). No `Pernix.*` package other than core project ref. No Npgsql.
- Copied from outbox EF client, never referenced.
- Shared files: none expected. Test project gains `ProjectReference` to `src/Pernix.AuditTrail.PostgreSql` (own test csproj, not shared). Microsoft.Extensions.DependencyInjection and Logging come transitively through EF Core. If design finds a needed shared-file change (`Directory.Packages.props`, `AuditTrail.slnx`, README, `docs/adr`), it is listed in design.md for coordinator approval before implementation.

### Performance
- Hot path: `EnqueueAudit` (one list add, no allocation beyond list growth), interceptor events on contexts with no queued entries (one service lookup, no allocation), commit flush (one writer list call, queue passed without copy). No LINQ, no reflection on hot path.

### Security
- Error and log text name APIs, context type and counts, never entry values or snapshot content (Principle 6).

### Reliability
- Same transaction, fail closed is the only write mode. No fallback, retry or buffering beyond the transaction's life.
- Package never owns a transaction (Principle 2).

### Usability
- Every public member has XML docs stating guards, exceptions, transaction ownership, commit-time `created_at`, the buffer-reference caveat (snapshot bytes held until commit or rollback), and the unguarded `GetDbTransaction().Commit()` path.

## Open questions

1. [x] **Q1 commit that bypasses EF (`GetDbTransaction().Commit()`, raw SQL commit).** ADR 0001 point 4 asks "a commit path that bypasses the interceptor throws a named error". No interceptor sees this commit, so no error can precede it: business writes commit, queued entries do not. Direction point 1 says fail closed is the only write mode. ADR direction point, needs ruling.
   - O1 (recommended): copy outbox (drop + Warning) and add fail-loud detection: at the context's next EF-visible use (`SaveChanges`, `EnqueueAudit`, `BeginTransaction`, `UseTransaction`, `AppendAsync(DbContext, …)`), if queue non-empty and bound `DbTransaction` is completed (`Connection is null`), throw a named bypassed-commit error and clear the queue. Dispose keeps Warning only (no throw from `Dispose`). Docs and XML state the residual gap. Pernix Architect records the limit as a clarification on ADR 0001 point 4.
   - O2: also flush the queue inside `SavingChangesAsync` when a transaction exists, so entries enqueued before the last `SaveChanges` survive a bypassed commit. Narrows the gap to enqueue-after-last-save. Departs from outbox (rows not last writes; harmless for audit) and makes sync `SaveChanges` with a queue throw.
   - O3: outbox copy only (Warning, documented loss case).

   **Ruling: O1.** Outbox drop + Warning, plus fail-loud `BypassedCommit` at next EF-visible use. Residual gap documented. Pernix Architect adds the clarification to `pernix-architecture` ADR 0001 point 4, cited. Parity kept on the explicit-transaction rule: `SaveChanges` with a non-empty queue and no EF transaction throws. Applied: Req 4 AC1 (unchanged, parity), AC6, AC7, AC8, Req 9 AC3.
2. [x] **Q2 discard Warning content.** Outbox logs table text from `IOutboxPublisher.Table`. Core `IAuditTrailWriter` has no table property. O1 (recommended): log count and context type only, no core change. O2: add a table/name member to core `IAuditTrailWriter` (public API change of a merged package, escalate).
   **Ruling: O1.** Count and context type, no core change. Applied: Req 4 AC6.
3. [x] **Q3 shape of named errors.** O1 (recommended): one public `sealed class AuditTrailQueueException : InvalidOperationException` with a public `Reason` enum (`NoQueue`, `NoTransaction`, `NoTransactionAtSave`, `UsedTransaction`, `SyncCommit`, `PoisonedTransaction`, `RetryingStrategyWithoutTransaction`, `UseAuditTrailTwice`, plus `BypassedCommit` if Q1 O1). Existing `catch (InvalidOperationException)` still works, callers branch on `Reason`, matches P3 precedent of named exception types. O2: outbox copy, plain `InvalidOperationException` with fixed message constants, codes only in docs.
   **Ruling: O1.** Sealed `AuditTrailQueueException : InvalidOperationException` with `Reason` enum, `BypassedCommit` included. Applied: Req 4 AC10, Req 9 AC3.
4. [x] **Q4 savepoints.** Outbox: rollback to a savepoint does not drop messages enqueued after it. For audit that commits a row describing a rolled-back change. O1 (recommended): interceptor records queue length at `CreatedSavepoint` and truncates the queue at `RolledBackToSavepoint` (EF Relational interceptor events, no provider code). EF's own per-`SaveChanges` savepoint is covered by the same rule. O2: outbox copy, documented limitation.
   **Ruling: O1.** Savepoint truncation. Applied: Req 6 AC4, Req 9 AC3.
5. [x] **Q5 public names.** Proposed: `UseAuditTrail(IAuditTrailWriter)`, `EnqueueAudit(this DbContext, AuditEntry)`, `IAuditTrailQueue<TContext>.Enqueue(AuditEntry)`, `AddAuditTrailQueue<TContext>()`, `IAuditTrailWriter.AppendAsync(this, DbContext, …)` extensions in `AuditTrailWriterDbContextExtensions`. Confirm or rename. New package only, no existing API affected.
   **Ruling:** names agreed as proposed. No AC change.

## Links

- Direction: `pernix-architecture/blocks/audit-trail.md` point 1, package table
- ADRs: `pernix-architecture/adr/0001-transactional-row-writer-pattern.md` points 1, 2, 4, 6; `docs/adr/0001-repository-layout-and-release-unit.md` D3, D4
- Principles: `pernix-architecture/PRINCIPLES.md` 2, 3, 4, 5, 6
- Specs: `docs/specs/2026-12-08-core-package/`, `docs/specs/2026-12-08-postgresql-writer/`
- Pattern reference: `pernix-outbox-relay/client/src/Pernix.OutboxRelay.Client.EntityFrameworkCore`, `pernix-outbox-relay/docs/client-packages.md`
- Background: generic audit trail blueprint §10, §11 item 4
