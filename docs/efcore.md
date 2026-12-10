# EF Core

`Pernix.AuditTrail.EntityFrameworkCore` writes audit rows in the transaction of a `DbContext`. It adds nothing to your EF model and never begins, commits, rolls back or disposes the transaction. It writes through an `IAuditTrailWriter`, so EF adopters install `Pernix.AuditTrail.PostgreSql` too.

## Dependencies

| Package | Direct dependencies (floor) |
|---|---|
| `Pernix.AuditTrail.EntityFrameworkCore` | `Pernix.AuditTrail`, `Microsoft.EntityFrameworkCore.Relational` `8.0.10` |

The EF package has no Npgsql dependency and stays provider-neutral. Npgsql `8.0.5` appears only in the EF floor test project, as the lowest Npgsql that `Npgsql.EntityFrameworkCore.PostgreSQL` `8.0.10` accepts. It is a test provider floor, not a package requirement. Your provider version comes from your own `Npgsql.EntityFrameworkCore.PostgreSQL` reference.

## Which path do I use

| Your code holds | API |
|---|---|
| A transaction the context began, append now | `writer.AppendAsync(dbContext, entry)` |
| A `SaveChanges` unit of work, append at commit | `UseAuditTrail(writer)` plus `dbContext.EnqueueAudit(entry)` or `IAuditTrailQueue<TContext>.Enqueue(entry)` |
| A transaction from `Database.UseTransaction`, or one you commit outside EF | `writer.AppendAsync(dbContext, entry)` before completing it |
| A `TransactionScope` | `writer.AppendEnlistedAsync(dbContext.Database.GetDbConnection(), entry)` |

## Register the queue

<!-- snippet: efcore-register -->
```csharp
services.AddPostgreSqlAuditTrailWriter("audit.audit_trail");
services.AddDbContext<AppDb>((sp, options) => options
    .UseNpgsql(connectionString)
    .UseAuditTrail(sp.GetRequiredService<IAuditTrailWriter>()));
services.AddAuditTrailQueue<AppDb>();
```

`UseAuditTrail` works with `AddDbContext`, `AddDbContextPool`, `AddDbContextFactory` and `AddPooledDbContextFactory`. `AddAuditTrailQueue<TContext>` registers a scoped `IAuditTrailQueue<TContext>` for contexts registered scoped. Contexts from `IDbContextFactory<TContext>` call `EnqueueAudit` directly.

## Queue contract

<!-- snippet: efcore-queue-contract -->
```csharp
await using var transaction = await db.Database.BeginTransactionAsync(ct);

db.Accounts.Update(account);
db.EnqueueAudit(entry);
await db.SaveChangesAsync(ct);

await transaction.CommitAsync(ct);
```

At `CommitAsync` the interceptor writes the queue with one `IAuditTrailWriter` list call, in enqueue order, inside the transaction and before the commit. `created_at` is the commit time and all rows of one commit share it. `Rollback[Async]` through EF clears the queue.

Guards fail closed with `AuditTrailQueueException`, whose `AuditTrailQueueReason` names the case:

| Reason | Raised when |
|---|---|
| `NoQueue` | The context has no `UseAuditTrail`. |
| `NoTransaction` | `AppendAsync(DbContext, …)` found no current EF transaction. |
| `NoTransactionAtSave` | `SaveChanges` ran with queued entries and no EF transaction. Nothing is saved. |
| `UsedTransaction` | Enqueue while the current transaction came from `Database.UseTransaction`, or `Database.UseTransaction` called while entries are queued. |
| `SyncCommit` | Synchronous `Commit` with queued entries. The transaction is not committed. |
| `PoisonedTransaction` | Commit after a failed queue write in the same transaction. |
| `RetryingStrategyWithoutTransaction` | Enqueue under a retrying execution strategy with no current EF transaction. |
| `UseAuditTrailTwice` | `UseAuditTrail` called twice on one options builder. |
| `BypassedCommit` | The transaction holding queued entries was completed outside EF. See below. |

Entries dropped without a commit are logged as Warning `AuditEntriesDiscarded` with the count and the context type, through the context's `ILoggerFactory`.

## Residual gaps: bypassed commits

A commit that no EF interceptor sees cannot fail closed: the business writes commit and the queued entries are not written with them, and nothing can raise an error before that commit. This gap is accepted in `pernix-architecture` ADR 0001, "Clarification (2026-12-08): EF-invisible commits and savepoints" (point 4) and "Amendment (2026-12-09): precise limits of the EF clarification". The exact cases:

| Case | What happens |
|---|---|
| `GetDbTransaction().Commit()` | Business writes commit without the queued entries. Detected afterwards, see below. |
| Raw SQL `COMMIT` | Same as above. |
| `ExecuteUpdate` or `ExecuteDelete` outside an EF transaction | The statement commits on its own. Queued entries are not written with it. They stay queued for the next transaction the context begins, or are discarded with the Warning when the context is disposed or reset. No error is raised. |
| Bypassed commit, EF still holds the completed transaction | The next `SaveChanges[Async]`, `EnqueueAudit`, `IAuditTrailQueue<TContext>.Enqueue`, `AppendAsync(DbContext, …)` or `Commit[Async]` discards the entries and throws `BypassedCommit`. `BeginTransaction` and `UseTransaction` cannot detect it, because EF raises its own "already in a transaction" error first. |
| Bypassed commit, transaction already disposed (the usual `await using`) | Looks the same as a dispose without commit. Only the Warning `AuditEntriesDiscarded` is logged. No exception. |
| Raw `COMMIT`, then a new transaction on the same connection passed to `Database.UseTransaction` | Not detected when the provider returns the same `DbTransaction` instance (Npgsql). `CommitAsync` writes the entries in the new transaction, not the one that committed the business writes. The package adds no provider-specific check, and a test pins this behaviour. |

For a transaction you complete outside EF, write with `writer.AppendAsync(dbContext, entry)` before completing it, not with the queue.

## Savepoints

EF savepoint events carry no name, so the queue keeps a last-in-first-out stack of queue lengths. A rollback to a savepoint drops the entries enqueued after the most recent live savepoint. A rollback keeps the savepoint on the stack, because a repeated rollback to the same savepoint is valid SQL.

Truncation is exact only when no entries are queued between two savepoints that are both still live when the outer rollback happens. Example: create savepoint A, enqueue e1, create B, enqueue e2, roll back to B (e2 dropped), then roll back to A. B is still on the stack, so the queue truncates to B's length and keeps e1. Rolling back to an older named savepoint, or releasing one, also keeps the entries enqueued after it. The queue then writes extra rows for rolled-back work, but never loses a row. See `pernix-architecture` ADR 0001, "Amendment (2026-12-10): precise savepoint limit".
