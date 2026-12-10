# Pernix Audit Trail

**Record who changed what, when and why, in the same transaction as the change.**

Audit Trail is an intent-level, append-only history of aggregates for .NET and PostgreSQL. The application writes an audit entry with the actor, the action and the before and after state inside its own business transaction. Entries are read back by subject, type or scope with a structural diff.

[![CI](https://github.com/Pernix-Labs/pernix-audit-trail/actions/workflows/ci.yml/badge.svg)](https://github.com/Pernix-Labs/pernix-audit-trail/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-8.0-purple.svg)](https://dotnet.microsoft.com/)

The audit row is inserted on the business transaction and commits with it or not at all:

<!-- snippet: readme-append -->
```csharp
await using var connection = await dataSource.OpenConnectionAsync(ct);
await using var transaction = await connection.BeginTransactionAsync(ct);

// Business writes on connection and transaction.

var entry = new AuditEntry(
    new AuditSubject("order", orderId.ToString()),
    action: "order.cancelled",
    actor: new AuditActor(userId, type: "user"),
    stateSchema: 1,
    before: AuditSnapshot.Json(before, AppJson.Default.OrderState),
    after: AuditSnapshot.Json(after, AppJson.Default.OrderState),
    comment: reason);
await auditWriter.AppendAsync(transaction, entry, ct);

await transaction.CommitAsync(ct);
```

`AppendAsync` inserts on the transaction's connection and never commits, rolls back or disposes the transaction.

## At a glance

Business write and audit row commit together → rows land in a table partitioned by month on `created_at` → readers page through them by subject, subject type, subject-id prefix or scope → `record.Changes()` returns the field-level diff between `before` and `after`.

## Contents

- [Why](#why)
- [Packages & installation](#packages--installation)
  - [Tested versions](#tested-versions)
- [Quick start](#quick-start)
  - [1. Create the audit table](#1-create-the-audit-table)
  - [2. Grant privileges](#2-grant-privileges)
  - [3. Register](#3-register)
  - [4. Append in a transaction](#4-append-in-a-transaction)
  - [5. Read a page](#5-read-a-page)
- [How it works](#how-it-works)
- [Guarantees](#guarantees)
  - [Identifiers](#identifiers)
  - [Non-goals](#non-goals)
- [Performance](#performance)
- [Documentation](#documentation)
- [Development](#development)
- [License](#license)

## Why

A history written after the commit is lost when the process fails between the two. A history derived from row changes (triggers, logical decoding) records which columns moved, not who acted, on whose behalf, or why.

- **Atomic.** The audit row commits with the business change or not at all.
- **Intent-level.** Each entry names the subject, the action, the actor and an optional reason, with typed `before` and `after` snapshots as `jsonb`.
- **Structural diff.** `AuditDiff` compares snapshots field by field, with keyed arrays and member-order independence.
- **Append-only for the app role.** The app role gets INSERT and SELECT only. An optional trigger also rejects UPDATE, DELETE and TRUNCATE for every role.
- **Sanctioned redaction.** `<prefix>_redact` replaces personal values with markers and records the call.
- **Bounded reads.** Every read has a time window, a page size and a keyset cursor. There is no offset and no count.

## Packages & installation

`net8.0`:

```shell
dotnet add package Pernix.AuditTrail.PostgreSql
dotnet add package Pernix.AuditTrail.EntityFrameworkCore   # EF Core adopters only
```

| Package | What it is | Direct dependencies (floor) |
|---|---|---|
| `Pernix.AuditTrail` | Contracts (`AuditEntry`, `IAuditTrailWriter`, `IAuditTrailReader`), typed snapshots and the diff engine (`AuditDiff`). | None |
| `Pernix.AuditTrail.PostgreSql` | Writer (`PostgreSqlAuditTrailWriter`), reader (`PostgreSqlAuditTrailReader`), DI (`AddPostgreSqlAuditTrailWriter`, `AddPostgreSqlAuditTrailReader`) and the DDL scripts (`AuditTrailSchema`). | `Pernix.AuditTrail`, `Npgsql` `8.0.3`, `Microsoft.Extensions.DependencyInjection.Abstractions` `8.0.0` |
| `Pernix.AuditTrail.EntityFrameworkCore` | Commit-time queue (`UseAuditTrail`, `AddAuditTrailQueue`, `EnqueueAudit`, `IAuditTrailQueue<TContext>`) and `DbContext` append overloads. | `Pernix.AuditTrail`, `Microsoft.EntityFrameworkCore.Relational` `8.0.10` |

The EF package has no Npgsql dependency. EF adopters install `Pernix.AuditTrail.PostgreSql` too, because the queue writes through an `IAuditTrailWriter`.

Releases are cut from `audittrail/vX.Y.Z` tags on `main`, which publish all three packages at one version to nuget.org. No version is released yet.

### Tested versions

CI runs every test project on every pull request and push to `main`. Tests run on .NET 10 against the `net8.0` assets.

| Leg | PostgreSQL | Packages | Test project |
|---|---|---|---|
| PostgreSql, central | `postgres:17.11` | `Npgsql` `10.0.3`, `Microsoft.Extensions.DependencyInjection.Abstractions` `10.0.14` | `Pernix.AuditTrail.PostgreSql.Integration.Tests` |
| PostgreSql, floor | `postgres:13.23` | `Npgsql` `8.0.3`, `Microsoft.Extensions.DependencyInjection.Abstractions` `8.0.2` | `Pernix.AuditTrail.PostgreSql.Floor.Integration.Tests` |
| EF Core, central | `postgres:17.11` | `Microsoft.EntityFrameworkCore.Relational` `10.0.14`, `Npgsql.EntityFrameworkCore.PostgreSQL` `10.0.3`, `Npgsql` `10.0.3` | `Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests` |
| EF Core, floor | `postgres:13.23` | `Microsoft.EntityFrameworkCore.Relational` `8.0.10`, `Npgsql.EntityFrameworkCore.PostgreSQL` `8.0.10`, `Npgsql` `8.0.5` | `Pernix.AuditTrail.EntityFrameworkCore.Floor.Integration.Tests` |

- **DI abstractions.** The package declares `8.0.0`. The floor leg exercises `8.0.2`, because the test tooling (Testcontainers, SSH.NET) pulls `Microsoft.Extensions.Logging.Abstractions` `8.0.3`, which needs it.
- **Npgsql `8.0.5`** in the EF floor leg is only the test provider floor that `Npgsql.EntityFrameworkCore.PostgreSQL` `8.0.10` requires. It is not a package requirement.
- **Floor exclusion.** The PostgreSql floor leg runs every PostgreSql integration test except `ReadPlanTests`, which uses `EXPLAIN (GENERIC_PLAN)` (PostgreSQL 16 and later).

## Quick start

The examples use table `audit.audit_trail`, the default name prefix (`audit_trail`) and app role `audit_app`. `OrderState` is your snapshot record and `AppJson` your source-generated `JsonSerializerContext`.

### 1. Create the audit table

<!-- snippet: readme-create-table -->
```csharp
var table = AuditTable.Parse("audit.audit_trail");
var builder = DeployChanges.To.PostgresqlDatabase(connectionString);

foreach (var script in AuditTrailSchema.Scripts(table))
{
    builder.WithScript($"audit.audit_trail/{script.Name}", script.Sql);
}
```

`AuditTrailSchema.Scripts` returns the mandatory scripts in `Version` order, rendered for your table. The package returns text and never runs DDL: your migration tool applies it. The example uses DbUp. EF Core migrations, Flyway, the optional `ImmutabilityScripts` and the committed-files test: [Migrations](docs/migrations.md). The schema `audit` and the roles must exist first: the scripts create neither.

The table has no default partition, so create partitions ahead, as the table owner, from a migration or a scheduler:

```sql
SELECT audit.audit_trail_create_partitions(3);
```

An insert for a month without a partition fails and rolls back the business write. Alert on `audit.audit_trail_partition_headroom()`: [Partitions](docs/partitions.md).

### 2. Grant privileges

<!-- snippet: readme-grant-privileges -->
```csharp
var runAlways = new SqlScriptOptions { ScriptType = ScriptType.RunAlways };
builder.WithScript("audit.audit_trail/privileges", AuditTrailSchema.PrivilegesScript(table, "audit_app"), runAlways);
```

The app role gets INSERT and SELECT on the table, plus `USAGE` on its schema and `id` sequence, nothing else. The script is unversioned and re-runnable. Redaction roles: [Redaction](docs/redaction.md#roles).

### 3. Register

<!-- snippet: readme-register -->
```csharp
services.AddPostgreSqlAuditTrailWriter("audit.audit_trail");
services.AddPostgreSqlAuditTrailReader("audit.audit_trail");
```

Each call registers a singleton (`IAuditTrailWriter`, `IAuditTrailReader`). The writer stamps `created_at` from the container's `TimeProvider`, `TimeProvider.System` when you register none. Keyed variants: `AddKeyedPostgreSqlAuditTrailWriter`, `AddKeyedPostgreSqlAuditTrailReader`.

### 4. Append in a transaction

**ADO.NET or Dapper.** The snippet at the top of this page: business writes, `auditWriter.AppendAsync(transaction, entry, ct)`, then commit. A list overload writes several entries in one call. Under a `TransactionScope`, use `AppendEnlistedAsync(connection, entry, ct)`.

**EF Core.**

<!-- snippet: readme-register-queue -->
```csharp
services.AddDbContext<AppDb>((sp, options) => options
    .UseNpgsql(connectionString)
    .UseAuditTrail(sp.GetRequiredService<IAuditTrailWriter>()));
services.AddAuditTrailQueue<AppDb>();
```

<!-- snippet: readme-enqueue -->
```csharp
await using var transaction = await db.Database.BeginTransactionAsync(ct);

db.Orders.Update(order);
db.EnqueueAudit(entry);
await db.SaveChangesAsync(ct);

await transaction.CommitAsync(ct);
```

At `CommitAsync` the interceptor writes the queued entries inside the transaction, before the commit. Commits that bypass EF cannot fail closed: [EF Core](docs/efcore.md#residual-gaps-bypassed-commits).

### 5. Read a page

<!-- snippet: readme-read-page -->
```csharp
var window = new AuditTimeWindow(
    new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero),
    new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));

AuditPage page = await auditReader.BySubjectAsync(
    connection, transaction: null, new AuditSubject("order", orderId.ToString()), window,
    AuditReadDirection.NewestFirst, pageSize: 50, cursor: null, ct);

foreach (AuditRecord record in page.Records)
{
    foreach (AuditChange change in record.Changes())
    {
        Console.WriteLine($"{record.CreatedAt:O} {record.Action} {record.Actor.Id} {change.Kind} {change.Path}");
    }
}
```

The reader runs on your open connection and performs no authorization. Pass `page.NextCursor` to read the next page. It is `null` after the last page. Other read kinds, paging and cost: [Reads](docs/reads.md).

## How it works

`AuditTrailSchema` renders the DDL: a table partitioned by month on `created_at`, read indexes, partition helpers, the redaction function, and optional immutability triggers. Your migration tool applies it.

The writer inserts one row per entry on the caller's transaction, with `created_at` from the application clock. It reads nothing back and never commits. A missing partition raises `AuditPartitionMissingException`, and the caller's transaction cannot commit its business write. The EF Core package queues entries on the `DbContext` and writes them through the same writer when EF commits its transaction.

The reader pages with a keyset on `(created_at, id)` and an opaque cursor bound to the read and the table text. Order is the application clock, not commit order. `before` and `after` are returned as UTF-8 JSON. `AuditRecord.Changes()` diffs them with `AuditDiff.CompareUtf8`, so the diff is computed at read time and not stored.

## Guarantees

- **Append-only for the app role.** With `PrivilegesScript` applied, the app role holds INSERT and SELECT only and cannot change or delete rows.
- **Privileges are the guarantee.** The immutability trigger (`ImmutabilityScripts`) is optional. It rejects UPDATE, DELETE and TRUNCATE for every role, except the UPDATE made by `<prefix>_redact`.
- **Not tamper-evident.** The database owner can drop or disable triggers, and a superuser can bypass them. Nothing detects a changed or removed row.
- **Retention by partition.** `DETACH PARTITION` and `DROP TABLE` of a partition are the sanctioned retention path. The immutability trigger does not block them. Both need table ownership, which the app role does not have: [Retention](docs/partitions.md#retention).

### Identifiers

`subject_id`, `actor_id` and `on_behalf_of` (`AuditSubject.Id`, `AuditActor.Id`, `AuditActor.OnBehalfOf`) must be opaque identifiers, never e-mail addresses or names. Redaction cannot reach them: `<prefix>_redact` changes only `before`, `after`, `description` and `comment`. Personal data belongs in the snapshots, where it can be redacted: [Redaction](docs/redaction.md).

### Non-goals

- **Tamper evidence.** No hash chain or signature.
- **Retention scheduling.** The package drops no partition. Your tooling runs retention.
- **SIEM shipping.** The package ships nothing. Compose it with `pernix-outbox-relay` in the same transaction: [SIEM](docs/siem.md).
- **Automatic change capture.** No trigger or interceptor derives entries from row changes. Your code writes each entry.

## Performance

Allocated bytes per operation. Median of 3 runs.

| Path | B/op |
|---|---:|
| Append one entry, update or create, 256 B to 64 KiB snapshot (incl. about 1.1 KB empty transaction) | 5,735–5,856 |
| Append a list of 10 entries, update or create, 256 B to 64 KiB snapshots | 37,212–37,440 |
| Read one page of 50 rows, prefix and scope reads, 100k or 1M rows | 49,628–51,540 |
| `AuditDiff.AreSameUtf8`, every shape and size | **0** |
| `AuditDiff.CompareUtf8`, equal documents | **0** |

- **Allocations do not grow with snapshot size.** Time does, as PostgreSQL writes the `jsonb` values.
- **`V003` trigger cost is within run-to-run noise** for ordinary rows, both update rows and create rows (`before` null).
- **Prefix reads examine every matching row in the window** and keep the top N, so their time grows with matches. Scope reads, the unscoped branch included, stay flat from 100k to 1M rows.

> _Measured on `avataraps/spec-bench-docs`, 2026-12-09, write figures at `b44a3e2`, read and diff figures at `e9f55e3`: Apple M6, .NET 10.0.15, `postgres:17.11` in a local container. These are allocation figures, not throughput. Absolute numbers vary by hardware and runtime. Every table, the plans, the method and how to reproduce: [`BENCHMARKS.md`](BENCHMARKS.md)._

## Documentation

| Page | Contents |
|---|---|
| [`docs/migrations.md`](docs/migrations.md) | Script order, EF Core migrations, DbUp, Flyway, committed-files test. |
| [`docs/partitions.md`](docs/partitions.md) | Partition helper, headroom alerting, missing-partition error, clock skew, retention. |
| [`docs/reads.md`](docs/reads.md) | Read kinds, keyset paging, cursor, order, read cost. |
| [`docs/redaction.md`](docs/redaction.md) | `<prefix>_redact`, roles, markers, reading redacted rows, erasing a person. |
| [`docs/efcore.md`](docs/efcore.md) | EF Core queue, `DbContext` append, residual gaps of bypassed commits, savepoints. |
| [`docs/siem.md`](docs/siem.md) | Shipping audit events through `pernix-outbox-relay` in the same transaction. |
| [`BENCHMARKS.md`](BENCHMARKS.md) | What is measured, results, how to reproduce. |
| [`docs/schema/postgresql/`](docs/schema/postgresql/) | Committed DDL scripts, equal to the package scripts. |
| [`docs/adr/`](docs/adr/), [`docs/specs/`](docs/specs/) | Decisions and specs. Layout of `docs/`: [`docs/README.md`](docs/README.md). |

## Development

```shell
dotnet build -c Release
dotnet test        # PostgreSQL tests need Docker
```

Benchmarks run locally in Release only and are not part of CI: [Method](BENCHMARKS.md#method).

## License

[MIT](LICENSE)
