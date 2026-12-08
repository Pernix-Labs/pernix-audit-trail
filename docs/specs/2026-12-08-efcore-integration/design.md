---
status: pending-review
createdAt: 2026-12-08T21:58:03Z
updatedAt: 2026-12-08T22:26:06Z
approvedAt: 2026-12-08T22:02:24Z
---

# Design: EF Core integration (Pernix.AuditTrail.EntityFrameworkCore)

**Spec ID:** 2026-12-08-efcore-integration
**Requirements:** [requirements.md](./requirements.md)

## Overview

Fill `src/Pernix.AuditTrail.EntityFrameworkCore`. Namespace `Pernix.AuditTrail.EntityFrameworkCore`, target `net8.0`, refs: core project, `Microsoft.EntityFrameworkCore.Relational` `8.0.10` floor. csproj unchanged (scaffold already right). No new package.

Public surface (7 types, one file each):
- `AuditTrailWriterDbContextExtensions`: `AppendAsync(this IAuditTrailWriter, DbContext, AuditEntry, ct)`, `AppendAsync(this IAuditTrailWriter, DbContext, IReadOnlyList<AuditEntry>, ct)`.
- `AuditTrailDbContextExtensions`: `EnqueueAudit(this DbContext, AuditEntry)`.
- `AuditTrailDbContextOptionsBuilderExtensions`: `UseAuditTrail(this DbContextOptionsBuilder, IAuditTrailWriter)`, generic overload.
- `IAuditTrailQueue<TContext>`: `Enqueue(AuditEntry)`.
- `AuditTrailEntityFrameworkServiceCollectionExtensions`: `AddAuditTrailQueue<TContext>()`.
- `AuditTrailQueueException : InvalidOperationException`, `AuditTrailQueueReason` enum.

Internal: `AuditTrailInterceptor`, `AuditQueue`, `AuditQueueFacade<TContext>`, `AuditTrailOptionsExtension`, `AuditQueueErrors`, `AuditQueueLog`, `DbTransactionState`.

## Probe findings (EF Core Relational 8.0.10 xml docs, outbox `EfBehaviourPinTests`, 2026-12-08)

Not repo code. Each is re-pinned by `EfBehaviourPinTests` (Testing Strategy).
- **F1.** `SavingChanges[Async]` fires with `Database.CurrentTransaction` null for plain save and inside `TransactionScope`. Throwing there sends no command.
- **F2.** Exception from `TransactionCommitting[Async]` prevents commit and propagates. `CurrentTransaction` unchanged.
- **F3.** Dispose of an uncommitted EF transaction raises no interceptor event. `CurrentTransaction` becomes null.
- **F4.** `TransactionStarted` `eventData.TransactionId` equals `IDbContextTransaction.TransactionId`. `CurrentTransaction` not yet assigned inside it.
- **F5.** `TransactionUsed` fires for `UseTransaction`. Exception there leaves `CurrentTransaction` null.
- **F6.** Failed `SaveChanges` in a user transaction raises `CreatingSavepoint` + `RollingBackToSavepoint` (EF's own savepoint), no transaction rollback event.
- **F7.** Savepoint events (`CreatedSavepoint`, `RolledBackToSavepoint`, `ReleasedSavepoint`, and async) carry `TransactionEventData` only: transaction, id, connection id. **No savepoint name.** Drives D4 and Q1.
- **F8.** `BeginTransaction` / `UseTransaction` (different `DbTransaction`) while `CurrentTransaction` is set throw EF's own `InvalidOperationException` ("connection is already in a transaction") before any interceptor event. Exception (pinned): `UseTransaction` with another connection's `DbTransaction` raises `TransactionUsed[Async]` while `CurrentTransaction` is still set, then EF throws "not associated with the current connection". The same-connection case (raw `COMMIT` while EF holds the transaction, then `BeginTransaction` or `UseTransaction` of a new `DbTransaction` on the same connection) is unpinned until task 5. Drives D5 and Q2.
- **F9.** Test assets (EF 10.0.14 via CPM) carry `Microsoft.Extensions.DependencyInjection` and `Microsoft.Extensions.Logging` transitively. No direct `PackageReference` needed in the test project.

## Code Reuse Analysis

Copy from `pernix-outbox-relay/client/src/Pernix.OutboxRelay.Client.EntityFrameworkCore` (Principle 3: copy, never reference).

### Existing Components to Leverage
- **`OutboxPublisherDbContextExtensions`** → `AuditTrailWriterDbContextExtensions`: null guards, `CurrentTransaction ?? throw`, `GetDbTransaction()`, forward task. Adds bypass check (D6).
- **`OutboxDbContextExtensions`** → `AuditTrailDbContextExtensions`: `Find ?? throw NoQueue`, `queue.Enqueue(context.Database, entry)`.
- **`OutboxDbContextOptionsBuilderExtensions`** → `AuditTrailDbContextOptionsBuilderExtensions`: twice check via `FindExtension`, `AddOrUpdateExtension`, `AddInterceptors`. Extension carries no table (Q2 ruling of requirements).
- **`OutboxOptionsExtension`** → `AuditTrailOptionsExtension`: `ApplyServices` scoped queue + `IResettableService` alias, `ShouldUseSameServiceProvider => other is ExtensionInfo`, `GetServiceProviderHashCode => 0`, `IsDatabaseProvider => false`. Verbatim except names.
- **`OutboxInterceptor`** → `AuditTrailInterceptor`: `ISaveChangesInterceptor` + `IDbTransactionInterceptor`, Guard/Started/Used/Committing/Committed/RollingBack handlers, `FlushAsync` with poison on failure. Extended: savepoint handlers (D4), bypass checks (D5), save-scope tracking.
- **`OutboxQueue`** → `AuditQueue`: `Find`, `Enqueue`, `Sync`, `Bind`, poison, pending, `RollBack`, `ResetState`, `IsConfiguredToRetry`, `Discard`. Extended: bound `DbTransaction` reference, savepoint stack, in-save flag, context type for log.
- **`OutboxQueueFacade<TContext>`**, **`IOutboxQueue<TContext>`**, **`OutboxEntityFrameworkServiceCollectionExtensions.AddOutboxQueue`** → audit equivalents, verbatim except names.
- **`OutboxErrors`** → `AuditQueueErrors`: message constants, adapted text.
- **`OutboxLog`** → `AuditQueueLog`: `LoggerMessage.Define<int, string>`, event id 1.
- **Outbox EF tests**: `EfBehaviourPinTests`, `CapturingLoggerProvider`, `CommandCountingInterceptor`, `ThrowingPublisher`/`RecordingPublisher` shapes, `ItemsDbContext`/`Item`, `EfUnitOfWorkShape`, test class split.
- **P3 test infra** (internal to `Pernix.AuditTrail.PostgreSql.Integration.Tests`, not referenceable): `AuditDatabase` (schema + `AuditTrailSchema.Scripts` + partition helper) and `FixedTimeProvider` copied into EF test project.
- **Core `IAuditTrailWriter`** XML docs: exception and transaction-ownership wording reused in `<remarks>`.

### Rejected reuse
- **Outbox `IOutboxPublisher.Table` in options extension and log**: core writer has no table (requirements Q2 ruling).
- **Outbox keyed route facade (`AddKeyedOutboxQueue`, `RouteScopedOutboxQueue`)**: no routes (NG7).
- **Outbox `Shared/RouteRules.cs` link**: not needed.
- **Outbox "rollback to savepoint keeps messages"**: replaced by D4 (Q4 ruling of requirements).

### Integration Points
- **Core `IAuditTrailWriter`**: only write path (D1). List overload gets the live queue list as `IReadOnlyList<AuditEntry>` (no copy, Req 1 AC2, Req 3 AC1).
- **`PostgreSqlAuditTrailWriter`** (P3): adopter's writer in practice. Its guards (completed transaction `InvalidOperationException`, NUL, missing partition) propagate unchanged (NG10). Tests only.
- **EF internal service provider**: hosts scoped `AuditQueue`, resolved per context instance.
- **Outbox relay `UseOutbox`** in the same context: independent interceptors, registration order = write order at commit. Recipe P7 (NG4).

## Architecture

```mermaid
graph TD
    subgraph Adopter
        APP[handler / unit of work]
        W[IAuditTrailWriter e.g. PostgreSqlAuditTrailWriter]
    end
    subgraph Package
        OB[UseAuditTrail] -->|AddOrUpdateExtension| OX[AuditTrailOptionsExtension]
        OB -->|AddInterceptors| I[AuditTrailInterceptor]
        OX -->|ApplyServices scoped| Q[AuditQueue per context]
        F[IAuditTrailQueue facade] --> E[EnqueueAudit]
        E --> Q
        A[AppendAsync DbContext] -->|bypass check| Q
        A -->|CurrentTransaction.GetDbTransaction| W
        I -->|Find| Q
        I -->|CommittingAsync: AppendAsync tx, queue| W
        Q --> L[AuditQueueLog Warning]
        Q --> X[AuditTrailQueueException]
        I --> X
    end
    APP --> F
    APP --> E
    APP --> A
```

Commit sequence (queue path):

```mermaid
sequenceDiagram
    participant H as Handler
    participant Ctx as DbContext
    participant I as AuditTrailInterceptor
    participant Q as AuditQueue
    participant W as IAuditTrailWriter
    H->>Ctx: BeginTransactionAsync
    Ctx->>I: TransactionStarted(id, dbTx)
    I->>Q: Sync(null), Bind(id, dbTx)
    H->>Q: EnqueueAudit(e1)
    H->>Ctx: SaveChangesAsync
    Ctx->>I: SavingChangesAsync
    I->>Q: Sync, bypass check, no-tx guard, inSave=true
    Ctx->>I: SavedChangesAsync
    I->>Q: inSave=false
    H->>Ctx: CommitAsync
    Ctx->>I: TransactionCommittingAsync
    I->>Q: bypass check, poison check
    I->>W: AppendAsync(dbTx, entries)
    alt write fails
        I->>Q: RecordPending, Poison (clear)
        I-->>H: writer exception, no commit
    else ok
        I->>Q: RecordPending, Clear
        Ctx->>I: TransactionCommittedAsync
        I->>Q: ResetPending
    end
```

### Modular Design Principles
- One public type per file. Internal: one concern each (interceptor = event routing, queue = state, errors = text, log = event definition, `DbTransactionState` = completion probe).
- Queue holds all mutable state. Interceptor and options extension stateless after construction (interceptor holds writer only).
- No reflection, no LINQ in package.

## Components and Interfaces

### AuditTrailWriterDbContextExtensions (public static)
```csharp
public static Task AppendAsync(this IAuditTrailWriter writer, DbContext context, AuditEntry entry, CancellationToken ct = default);
public static Task AppendAsync(this IAuditTrailWriter writer, DbContext context, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default);
```
1. `ArgumentNullException.ThrowIfNull` on `writer`, `context`, `entry` / `entries` (Req 1 AC4).
2. `current = context.Database.CurrentTransaction ?? throw Error(NoTransaction)` (Req 1 AC3).
3. `AuditQueue.Find(context)?.ThrowIfBypassed(current)` (Req 4 AC7, D6, Q3).
4. `return writer.AppendAsync(current.GetDbTransaction(), entry|entries, ct)`. No `async`, no copy (Req 1 AC1–2).
- Works with `UseTransaction` transactions (Req 1 AC6). No queue needed, never enqueues or writes queued entries (Req 1 AC5). Never begins, commits, opens (Req 1 AC7).
- XML: TransactionScope alternative `AppendEnlistedAsync(context.Database.GetDbConnection(), …)` (NG6), path for transactions committed outside EF (Req 4 AC8).

### AuditTrailDbContextExtensions (public static)
```csharp
public static void EnqueueAudit(this DbContext context, AuditEntry entry);
```
- Null guards. `AuditQueue.Find(context) ?? throw Error(NoQueue, context type)`. `queue.Enqueue(context.Database, entry)`.
- XML: commit with `CommitAsync`, enqueue-before-begin allowed, retrying-strategy rule, savepoint rule (D4 + LIFO limit), `created_at` = commit time (Req 3 AC6), entry and snapshot buffers referenced until commit or rollback, residual bypass gap (Req 4 AC8).

### AuditTrailDbContextOptionsBuilderExtensions (public static)
```csharp
public static DbContextOptionsBuilder UseAuditTrail(this DbContextOptionsBuilder builder, IAuditTrailWriter writer);
public static DbContextOptionsBuilder<TContext> UseAuditTrail<TContext>(this DbContextOptionsBuilder<TContext> builder, IAuditTrailWriter writer) where TContext : DbContext;
```
- Null guards. `builder.Options.FindExtension<AuditTrailOptionsExtension>() is not null` → `Error(UseAuditTrailTwice)` (Req 8 AC3).
- `AddOrUpdateExtension(new AuditTrailOptionsExtension())`, `AddInterceptors(new AuditTrailInterceptor(writer))` (Req 8 AC1).

### AuditTrailOptionsExtension (internal)
- `ApplyServices`: `AddScoped<AuditQueue>()`, `AddScoped<IResettableService>(sp => sp.GetRequiredService<AuditQueue>())`.
- `Info`: `IsDatabaseProvider false`, `LogFragment "using Pernix audit trail "`, `GetServiceProviderHashCode 0`, `ShouldUseSameServiceProvider(other) => other is ExtensionInfo`, debug info `Pernix:AuditTrail = 1`. Writer stays on the interceptor, not in the provider key: one internal provider per configuration shape, no rebuild per writer (Req 8 AC6). No model, convention or provider service change.

### IAuditTrailQueue<TContext> / AuditQueueFacade<TContext> / AuditTrailEntityFrameworkServiceCollectionExtensions
- `void Enqueue(AuditEntry entry)` → `context.EnqueueAudit(entry)` on the scope's `TContext`.
- `AddAuditTrailQueue<TContext>(this IServiceCollection services)`: null guard, `TryAddScoped<IAuditTrailQueue<TContext>, AuditQueueFacade<TContext>>()` (Req 8 AC4). DI abstractions come through EF Core (Req 8 AC5).
- XML: needs scoped context (`AddDbContext`, `AddDbContextPool`). Factory-created contexts call `EnqueueAudit`.

### AuditTrailQueueException (public) / AuditTrailQueueReason (public enum)
```csharp
public enum AuditTrailQueueReason
{
    NoQueue = 1, NoTransaction, NoTransactionAtSave, UsedTransaction, SyncCommit,
    PoisonedTransaction, RetryingStrategyWithoutTransaction, UseAuditTrailTwice, BypassedCommit,
}

public sealed class AuditTrailQueueException : InvalidOperationException
{
    internal AuditTrailQueueException(AuditTrailQueueReason reason, string message);
    public AuditTrailQueueReason Reason { get; }
}
```
- Explicit values from 1 (default 0 never valid). Internal ctor: only the package raises it (P3 `AuditPartitionMissingException` precedent). Message from `AuditQueueErrors` per reason (Req 4 AC10).

### AuditQueueErrors (internal static)
`Create(AuditTrailQueueReason reason)` and `NoQueue(DbContext)`. Message first sentences (fix named, no values):

| Reason | Message |
|---|---|
| `NoQueue` | `DbContext type '<Name>' has no audit queue. Call UseAuditTrail(writer) on its DbContextOptionsBuilder.` |
| `NoTransaction` | `The context has no current EF transaction. Begin one with Database.BeginTransactionAsync before appending. Inside a TransactionScope, use IAuditTrailWriter.AppendEnlistedAsync(context.Database.GetDbConnection(), ...).` |
| `NoTransactionAtSave` | `SaveChanges was called with queued audit entries and no EF transaction, so the entries could not be written atomically. Nothing was saved. Begin a transaction with Database.BeginTransactionAsync and commit it with CommitAsync, or append in your own transaction with IAuditTrailWriter.AppendAsync(DbContext, ...).` |
| `UsedTransaction` | `The context's transaction came from Database.UseTransaction. The audit queue writes only in transactions the context begins with Database.BeginTransaction[Async]. Call IAuditTrailWriter.AppendAsync(DbContext, ...) after the business writes instead.` |
| `SyncCommit` | `The EF transaction has queued audit entries, which are written asynchronously at commit. Commit with CommitAsync. The transaction was not committed.` |
| `PoisonedTransaction` | `Writing the queued audit entries failed in an earlier commit of this EF transaction. Roll back or dispose the transaction and re-run the unit of work on a fresh context.` |
| `RetryingStrategyWithoutTransaction` | `The context's execution strategy retries on failure and the context has no current EF transaction, so a retry could commit the business writes without this entry. The entry was not queued. Enqueue inside the operation passed to Database.CreateExecutionStrategy().ExecuteAsync, after Database.BeginTransactionAsync.` |
| `UseAuditTrailTwice` | `UseAuditTrail was already called on this DbContextOptionsBuilder. A context has one audit queue and one writer.` |
| `BypassedCommit` | `The EF transaction holding queued audit entries was completed outside EF, for example by GetDbTransaction().Commit(), so its business writes may have committed without them. The queued entries were discarded. Commit with CommitAsync, or write with IAuditTrailWriter.AppendAsync(DbContext, ...) before completing the transaction outside EF.` |

### AuditQueueLog (internal static)
`LoggerMessage.Define<int, string>(Warning, new EventId(1, "AuditEntriesDiscarded"), "Discarded {Count} queued audit entries for DbContext {ContextType}. The context was disposed or returned to the pool, or its EF transaction ended without CommitAsync or a rollback through EF.")`. Category `Pernix.AuditTrail.EntityFrameworkCore.AuditQueue`. Context type = `GetType().Name`. No table, no values (Req 4 AC6).

### DbTransactionState (internal static)
- `IsCompleted(DbTransaction t)`: true when `t.Connection is null`, or when reading `t.IsolationLevel` throws `InvalidOperationException` or `ObjectDisposedException`. Provider-neutral, same probe as the outbox and P3 `ConnectionOf` guard. Npgsql 10.0.3 keeps `Connection` non-null after `GetDbTransaction().Commit()` and after raw SQL `COMMIT`, and throws `InvalidOperationException` from `IsolationLevel` on a completed transaction (pinned in `EfBehaviourPinTests`; R1). Probe ruling 2026-12-09, fix lands in task 5.

### AuditQueue (internal, `IResettableService`, `IDisposable`)
Ctor `(ICurrentDbContext current, ILoggerFactory loggerFactory)` from EF internal provider.

State:

| Field | Meaning |
|---|---|
| `List<AuditEntry> entries` | queue, enqueue order (Req 2 AC7) |
| `Guid boundTxId`, `bool boundIsUsed`, `DbTransaction? boundDbTransaction` | transaction the entries belong to. Set at `TransactionStarted` / `TransactionUsed`, or at enqueue under a current transaction |
| `Guid poisonedTxId` | failed flush (Req 4 AC3–4) |
| `Guid pendingTxId`, `int pendingCount` | flushed, commit not yet confirmed (outbox) |
| `List<int>? savepoints` | queue length per live adopter savepoint, LIFO (D4). Lazy |
| `bool inSave` | inside `SaveChanges`: savepoint events are EF's own, ignored (D4) |
| `IExecutionStrategy? executionStrategy` | cached for retry check |

Operations:
- `Find(DbContext?)`: `((IInfrastructure<IServiceProvider>)context).Instance.GetService(typeof(AuditQueue)) as AuditQueue`. No allocation.
- `Enqueue(DatabaseFacade db, AuditEntry e)`: `current = db.CurrentTransaction`; `current is null && IsConfiguredToRetry` → `RetryingStrategyWithoutTransaction` (Req 2 AC5); `Sync(current)`; `ThrowIfBypassed(current)`; `current is not null && boundIsUsed` → `UsedTransaction` (Req 2 AC6); `entries.Add(e)`; if `current` not null and unbound: bind id + `current.GetDbTransaction()`.
- `Sync(current)`: bound id set and `current` null or other id → `Discard(entries.Count)`, clear entries and savepoints, unbind. Pending id set and not current → `Discard(pendingCount)`, reset pending. (Outbox verbatim plus savepoint clear.) Covers F3 (dispose without event) and retry attempts (Req 7 AC2).
- `ThrowIfBypassed(current)`: `entries.Count > 0 && current is not null && current.TransactionId == boundTxId && boundDbTransaction is not null && DbTransactionState.IsCompleted(boundDbTransaction)` → `Discard(count)`, clear entries + savepoints, unbind, throw `BypassedCommit` (Req 4 AC7, D5).
- `Bind(id, dbTx, used)`, `Poison(id)` (clears entries), `IsPoisoned(id)`, `RecordPending`, `ResetPending`, `RollBack()` (clear entries, savepoints, unbind, reset pending), `Clear()`.
- Savepoints (D4): `SavepointCreated()` → push `entries.Count`; `RolledBackToSavepoint()` → if stack non-empty, `entries.RemoveRange(top, entries.Count - top)`, keep top; `SavepointReleased()` → pop if non-empty. All no-ops while `inSave`.
- `ResetState()` / `ResetStateAsync` / `Dispose()`: `Discard(entries.Count)`, clear all, unbind, unpoison, reset pending (Req 2 AC8, Req 6 AC2). Never throws (Req 4 AC7).
- `IsConfiguredToRetry(db)`: outbox verbatim (`ExecutionStrategy.MaxRetryCount > 0`, else `RetriesOnFailure`).
- `Discard(count)`: count 0 → return. Else `AuditQueueLog.Discarded(logger, count, current.Context.GetType().Name, null)`.

### AuditTrailInterceptor (internal, `ISaveChangesInterceptor`, `IDbTransactionInterceptor`)
Holds `IAuditTrailWriter writer`. Every handler: `q = AuditQueue.Find(eventData.Context)`, null → pass through.

| Event | Action |
|---|---|
| `SavingChanges[Async]` | `cur = Database.CurrentTransaction`; `q.Sync(cur)`; `q.ThrowIfBypassed(cur)`; `Count > 0 && cur is null` → `NoTransactionAtSave` (Req 4 AC1, F1); `q.inSave = true` |
| `SavedChanges[Async]`, `SaveChangesFailed[Async]`, `SaveChangesCanceled[Async]` | `q.inSave = false`. Also reset by `Sync`, `RollBack`, `TransactionCommitted` and `ResetState`, so a save aborted by another interceptor before EF raises a failed event cannot leave it set |
| `TransactionStarted[Async]` | `q.Sync(null)`; `q.Bind(id, result, used: false)`; `inSave` unchanged (EF's internal save transaction starts inside save) |
| `TransactionUsed[Async]` | `q.Sync(null)`; `Count > 0` → `UsedTransaction` (Req 4 AC2); `q.Bind(id, result, used: true)`. No rebind while `CurrentTransaction` is still set (F8 other-connection case): the queue keeps its binding and EF's own error follows |
| `TransactionCommitting` (sync) | bypass check on `transaction`; poisoned → `PoisonedTransaction`; `Count > 0` → `SyncCommit` (Req 5 AC1) |
| `TransactionCommittingAsync` | bypass check; poisoned → `PoisonedTransaction` (Req 4 AC4); `Count == 0` → pass (Req 3 AC3); else `FlushAsync` |
| `TransactionCommitted[Async]` | `q.ResetPending()`; clear savepoints |
| `TransactionRollingBack[Async]` | if `Count > 0` and `transaction` completed outside EF: `Discard` (Warning), then `q.RollBack()`. No throw (D7, Req 6 AC1) |
| `CreatedSavepoint[Async]`, `RolledBackToSavepoint[Async]`, `ReleasedSavepoint[Async]` | if `eventData.TransactionId == q.boundTxId`: matching queue op (D4, Req 6 AC4) |

- Bypass check at commit = `q.ThrowIfBypassed` with the EF transaction id from `eventData` (EF still holds it, D5).
- `FlushAsync`: `count = q.Count`; `await writer.AppendAsync(transaction, q.Entries, ct)`; catch → `RecordPending`, `Poison`, rethrow unchanged (Req 4 AC3, NG10); success → `RecordPending`, `Clear` (Req 3 AC1–2).
- Sync `SaveChanges` inside a transaction passes (Req 5 AC2). No sync-over-async anywhere (Req 5 AC3).

## Data Models

No EF model, entity, table or migration (Req 2 AC7, G5). Queue is in-memory per context instance (`AuditQueue` state table above). Rows reach the database only through `IAuditTrailWriter`.

## Decisions

- **D1.** Write through core `IAuditTrailWriter`. No own copy of a writer (ADR 0001 "or its own copy" not needed: core interface already takes `DbTransaction`). Package stays provider-neutral (NG9).
- **D2.** One exception type + public enum in its own file (`AuditTrailQueueReason.cs`), values from 1, internal ctor (requirements Q3 ruling).
- **D3.** Queue as scoped service in EF's internal provider, aliased as `IResettableService` (outbox). Pooling and dispose reset for free. Internal provider shared across configurations (Req 8 AC6).
- **D4 (F7).** Savepoint events carry no name. Queue keeps a LIFO stack of queue lengths for adopter savepoints: create → push, rollback-to → truncate to top and keep it (SQL keeps the savepoint), release → pop. Savepoint events inside `SaveChanges` are EF's own (F6) and ignored: no entry is enqueued inside a save, so truncating there is a no-op, and ignoring keeps EF's unreleased savepoint after a failed save off the stack. Limit: rollback or release of an adopter savepoint that is not the most recent live one is misattributed (see Q1).
- **D5 (F3, F8).** Bypass detected only while EF still holds the bound transaction (`CurrentTransaction.TransactionId == boundTxId`) and its `DbTransaction` is completed. Once EF disposes it (`await using`), a bypassed commit and an uncommitted dispose look the same (both completed, `CurrentTransaction` null), so the queue falls back to Warning via `Sync` (Req 4 AC6). `BeginTransaction` / `UseTransaction` while EF holds the transaction hit EF's own error first (F8). Detection points: `SaveChanges[Async]`, `EnqueueAudit`, `AppendAsync(DbContext, …)`, `Commit[Async]`. Not detected (pinned in `BypassedCommitTests`, task 5): raw `COMMIT` while EF holds the transaction, then a new `DbTransaction` on the same connection passed to `UseTransaction`. Npgsql returns the same `NpgsqlTransaction` instance, so EF treats `UseTransaction` as a no-op with no event, the completion probe sees it live again, and `CommitAsync` writes the queue in the new database transaction, not the one that committed the business rows. Ruling (Pernix Architect, O1): same residual gap as any commit EF never saw. Documented on `EnqueueAudit`, `AppendAsync(DbContext, …)` and here, no provider-specific transaction-id check (package stays provider-neutral). See Q2.
- **D6.** `AppendAsync(DbContext, …)` runs the read-only bypass check when the context has a queue. It never enqueues or writes queued entries. See Q3.
- **D7.** EF rollback after a bypassed commit: Warning + clear, no throw. Throwing from rollback paths (catch blocks, dispose) hides the original error.
- **D8.** Bypass check runs before poison check at commit, so a bypass is reported as `BypassedCommit`, not as the writer's completed-transaction error.
- **D9.** Bypass also logs the discard Warning before throwing: every drop of unwritten entries is logged once.

## Error Handling

### Error Scenarios
1. **Guard failure** (`NoQueue`, `NoTransaction`, `NoTransactionAtSave`, `UsedTransaction`, `SyncCommit`, `PoisonedTransaction`, `RetryingStrategyWithoutTransaction`, `UseAuditTrailTwice`, `BypassedCommit`): `AuditTrailQueueException` before any SQL of the failing operation (Req 4 AC9). Adopter sees reason + fix.
2. **Writer failure at `CommitAsync`** (NUL, missing partition, privilege, connection): writer exception unchanged, no commit, queue cleared, transaction poisoned. Business writes roll back when adopter disposes or rolls back (Req 4 AC3).
3. **Writer failure in `AppendAsync(DbContext, …)`**: propagates unchanged. Adopter decides transaction fate (core contract).
4. **Entries dropped without commit** (dispose, pool return, retry attempt, transaction ended outside EF and disposed): Warning `AuditEntriesDiscarded`, count + context type.
5. **Bypassed commit, EF already disposed the transaction**: Warning only. **Bypassed commit, then same-connection `UseTransaction` rebind on Npgsql** (D5): no error, no Warning, queue written in the new transaction. Ruling: residual gap, documented, no provider-specific check. Residual gap stated in XML docs, cites `pernix-architecture/adr/0001-transactional-row-writer-pattern.md` section "Clarification (2026-12-08): EF-invisible commits and savepoints" (point 4) and its "Amendment (2026-12-09): precise limits of the EF clarification", including bullet "Rebinding after a raw commit is not detected" (Req 4 AC8).
6. **Failed `SaveChanges` caught by adopter, then `CommitAsync`**: entries enqueued before the save are written (adopter chose to commit). XML note.

## Testing Strategy

Test project `tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests` (existing). Changes, own csproj only: add `ProjectReference` to `..\..\src\Pernix.AuditTrail.PostgreSql\Pernix.AuditTrail.PostgreSql.csproj`. No `PackageReference` change (F9). Delete `ScaffoldTests.cs`. Keep `PostgreSqlFixture`, `TestContainer`.

### Test infrastructure (copied)
- `AuditDatabase`: from P3 tests. Unique schema, `AuditTrailSchema.Scripts`, `create_partitions(1)`, plus business table `items (id serial PK, name text UNIQUE)` (unique drives F6 failure).
- `FixedTimeProvider`: from P3 tests.
- `Item`, `ItemsDbContext` (maps `items` only), `EfUnitOfWorkShape`, `CapturingLoggerProvider`, `CommandCountingInterceptor`, `EventRecorder`: from outbox tests.
- `RecordingWriter` (decorator recording calls and list identity), `ThrowingWriter` (fault injection): `IAuditTrailWriter` test doubles.
- Read-back helper: `SELECT action FROM <table> ORDER BY id`.

### Integration test classes (all on `postgres:17.11`, real `PostgreSqlAuditTrailWriter` unless noted)
- `EfBehaviourPinTests`: F1–F8 on EF 10 + Npgsql 10, including `DbTransaction.Connection is null` after `GetDbTransaction().Commit()` and after raw `COMMIT` via `ExecuteSqlRawAsync`, and savepoint events with no name.
- `AppendExtensionTests`: entry and list in current transaction, list passed by identity (Req 1 AC1–2), `NoTransaction` plain and in `TransactionScope` (Req 1 AC3), null guards (AC4), no `UseAuditTrail` needed (AC5), `UseTransaction` path (AC6), writer failure (NUL) rolls back business write (Req 9 AC2).
- `QueueCommitTests`: enqueue then commit, entries-only commit (Req 3 AC5), multiple `SaveChanges` with enqueues between, one writer call, order kept (Req 3 AC4, Req 9 AC5), shared `created_at` (Req 3 AC6), enqueue before begin (Req 2 AC4), facade via `AddAuditTrailQueue` (Req 8 AC4), unit-of-work shape.
- `FailureTests`: missing partition at commit (`FixedTimeProvider` in an uncovered month) → `AuditPartitionMissingException`, no business row (Req 9 AC2); `ThrowingWriter` → same exception instance, poisoned, second `CommitAsync` / `Commit` → `PoisonedTransaction` (Req 4 AC3–4).
- `GuardTests`: one test per `Reason`, asserting type, `Reason`, no command sent (`CommandCountingInterceptor`), nothing saved or queued: `NoQueue`, `NoTransactionAtSave` (plain and scope), `UsedTransaction` (enqueue under used, `UseTransaction` with queue), `SyncCommit` (transaction not committed), `UseAuditTrailTwice` (Req 2 AC2, AC6, Req 4 AC1–2, AC10, Req 5 AC1–2, Req 8 AC3).
- `BypassedCommitTests`: `GetDbTransaction().Commit()` then `SaveChangesAsync` / `EnqueueAudit` / `AppendAsync(DbContext, …)` / `CommitAsync` → `BypassedCommit`, queue cleared, Warning logged; raw `COMMIT` variant; `await using` dispose after bypass → Warning, no throw; context dispose → Warning, no throw (Req 4 AC6–7, Req 9 AC3).
- `RollbackTests`: `Rollback` / `RollbackAsync` / dispose of uncommitted transaction clear queue, next transaction writes only its own entries (Req 6 AC1, AC3, Req 9 AC4).
- `SavepointTests`: adopter savepoint, enqueue, rollback-to → later entries dropped, earlier kept; nested LIFO; release then rollback to outer; failed `SaveChanges` (unique violation) caught, commit → pre-save entries written once (Req 6 AC4, D4).
- `ExecutionStrategyTests`: Npgsql `EnableRetryOnFailure` + injected transient failure: failed attempt's entries dropped with Warning, retry writes its own; enqueue outside operation → `RetryingStrategyWithoutTransaction` (Req 2 AC5, Req 7).
- `PoolingTests`: `AddDbContextPool`, `AddPooledDbContextFactory`: lease starts empty, return with entries → Warning (Req 2 AC8, Req 6 AC2).
- `RegistrationTests`: null guards, typed builder return, same internal service provider for two contexts with different writers, model holds only `Item` (Req 8 AC1–2, AC6, Req 9 AC6).
- `DiscardLogTests`: Warning via `CapturingLoggerProvider`: event id 1, name `AuditEntriesDiscarded`, count, context type, no entry values (Req 9 AC7).

### End-to-End Testing
None. Benchmarks and docs P7.

## Risks

- **R1.** Bypass detection relies on the provider nulling `DbTransaction.Connection` or throwing from `IsolationLevel` once completed. Pinned for Npgsql 10 (CI) via `IsolationLevel`. Providers that null `Connection` are covered by the same probe. Npgsql 8.0.3 floor and other providers unpinned: a provider that does neither falls back to the writer's own completed-transaction error at commit (still fail closed) or to Warning.
- **R2.** EF floor `8.0.10` interceptor behaviour unpinned in CI (NG5, P7 floor matrix). F1–F8 rest on 8.0.10 xml docs + outbox pins until then.
- **R3.** Savepoint LIFO assumption (D4, Q1).
- **R4.** `ExecutionStrategy` decorator caveat copied from outbox: a custom strategy not deriving from `ExecutionStrategy` that forwards `RetriesOnFailure` reads false inside `ExecuteAsync`. XML note.

## Shared files

None needed. `Directory.Packages.props`, `AuditTrail.slnx`, README, `docs/adr` unchanged. Package csproj unchanged. Test csproj gains one `ProjectReference` (own project).

## Open questions

1. [x] **Q1 savepoint names unavailable (F7).** Req 6 AC4 says truncate "to that savepoint". EF savepoint events carry no name, and EF calls the provider without the command interceptor, so the package cannot learn which savepoint was rolled back to. O1 (recommended): LIFO stack (D4). Correct for EF's own savepoints and nested LIFO adopter use. Rolling back to or releasing an older live savepoint by name keeps entries enqueued after it (audit row for a rolled-back change, never a missing row). XML docs state the limit. O2: replace a provider service (`ISqlGenerationHelper` or transaction factory) to capture names. Rejected by Req 8 AC6 and NG9. O3: narrow Req 6 AC4 to adopter savepoints only through a package API (`CreateAuditSavepointAsync(name)`). New public API, scope growth.
   **Ruling: O1** (Pernix Architect). LIFO stack, errs toward an extra row, never a lost one. XML docs state the limit. Recorded in the Amendment (2026-12-09) savepoint bullet. Applied: D4, R3.
2. [x] **Q2 reach of `BypassedCommit` (Req 4 AC7).** Two legs of AC7 cannot fire: `BeginTransaction` and `UseTransaction` while EF holds the bypassed transaction throw EF's own error first (F8). And after the usual `await using` dispose, a bypassed commit is indistinguishable from an uncommitted dispose, so it logs Warning only (D5). `BypassedCommit` therefore fires at `SaveChanges`, `EnqueueAudit`, `AppendAsync(DbContext, …)` and `Commit[Async]` while EF still holds the transaction. O1 (recommended): accept, state it in XML docs, and pass it to the Pernix Architect for the ADR 0001 point 4 clarification wording. O2: none found that stays provider-neutral.
   **Ruling: O1.** The Pernix Architect amended the point 4 clarification to this wording: `pernix-architecture/adr/0001-transactional-row-writer-pattern.md` section "Clarification (2026-12-08): EF-invisible commits and savepoints" (point 4) and its "Amendment (2026-12-09): precise limits of the EF clarification", bypassed-commit bullet. Applied: D5, Error Handling 5.
3. [x] **Q3 Req 1 AC5 vs Req 4 AC7.** AC5: `AppendAsync(DbContext, …)` "SHALL NOT read or change the queue". AC7 lists it as a `BypassedCommit` detection point, which reads and clears the queue. O1 (recommended): AC7 wins (later ruling). `AppendAsync` runs the bypass check when a queue exists and otherwise never touches it (D6). Without it the P3 writer still throws its completed-transaction `InvalidOperationException`, so fail closed either way. O2: AC5 wins, drop `AppendAsync` from detection points.
   **Ruling: O1** (foreman). Req 4 AC7 wins. `AppendAsync(DbContext, …)` runs a read-only bypass check when a queue exists. Req 1 AC5 reworded to match. Applied: D6, `AuditTrailWriterDbContextExtensions` step 3.

## Links

- Requirements: [requirements.md](./requirements.md)
- ADRs: `pernix-architecture/adr/0001-transactional-row-writer-pattern.md` points 1, 2, 4, 6, sections "Clarification (2026-12-08): EF-invisible commits and savepoints" and "Amendment (2026-12-09): precise limits of the EF clarification", `docs/adr/0001-repository-layout-and-release-unit.md` D3, D4
- Related specs: `docs/specs/2026-12-08-core-package/`, `docs/specs/2026-12-08-postgresql-writer/` (writer guards, test infra)
- Pattern reference: `pernix-outbox-relay/client/src/Pernix.OutboxRelay.Client.EntityFrameworkCore`, `pernix-outbox-relay/client/tests/Pernix.OutboxRelay.Client.EntityFrameworkCore.Integration.Tests`, `pernix-outbox-relay/docs/client-packages.md`
