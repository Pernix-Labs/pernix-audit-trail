# Shipping audit events to a SIEM

The audit trail stores rows in PostgreSQL and ships nothing. To send audit events to a SIEM or any other consumer, publish a message through [`pernix-outbox-relay`](https://github.com/Pernix-Labs/pernix-outbox-relay) in the same transaction as the audit append. The relay delivers the message only after that transaction commits, so a shipped event always has a committed audit row and business write behind it, and a rolled-back unit of work ships nothing.

This is a composition in your code, not a feature of either block. Neither package depends on the other, and no type of one block references a type of the other. You install both, register both and call both inside one transaction.

## What you install

| Block | Packages | Gives you |
|---|---|---|
| Audit trail | `Pernix.AuditTrail.PostgreSql` (and `Pernix.AuditTrail.EntityFrameworkCore` for EF Core) | `IAuditTrailWriter`, `AddPostgreSqlAuditTrailWriter` |
| Outbox relay client | `Pernix.OutboxRelay.Client.PostgreSql` (and `Pernix.OutboxRelay.Client.EntityFrameworkCore` for EF Core) | `IOutboxPublisher`, `AddPostgreSqlOutboxPublisher` |

The relay itself runs as its own service and forwards outbox rows to your broker, from which the SIEM consumes. Its setup, outbox table and grants are documented in the relay repository.

<!-- snippet: siem-register -->
```csharp
services.AddPostgreSqlAuditTrailWriter("audit.audit_trail");
services.AddPostgreSqlOutboxPublisher("audit.outbox");
```

The app role needs the grants of both blocks: `AuditTrailSchema.PrivilegesScript` for the audit table and the relay's grants for the outbox table.

## ADO.NET and Dapper

Begin the transaction, make the business writes, append the audit entry, publish the message, commit. Both calls insert on the transaction's connection, and neither commits, rolls back or disposes it.

<!-- snippet: siem-ado -->
```csharp
await using var connection = await dataSource.OpenConnectionAsync(ct);
await using var transaction = await connection.BeginTransactionAsync(ct);

// Business writes on connection and transaction.

var entry = new AuditEntry(
    new AuditSubject("account", accountId.ToString()),
    action: "account.debited",
    actor: new AuditActor(userId),
    stateSchema: 1,
    before: AuditSnapshot.Json(before, AppJson.Default.AccountState),
    after: AuditSnapshot.Json(after, AppJson.Default.AccountState),
    correlationId: correlationId);
await auditWriter.AppendAsync(transaction, entry, ct);

var siemEvent = new AccountAuditEvent(accountId, "account.debited", userId, correlationId);
var message = OutboxMessage.Json(accountId.ToString(), siemEvent, AppJson.Default.AccountAuditEvent);
await outboxPublisher.PublishAsync(transaction, message, ct);

await transaction.CommitAsync(ct);
```

`AccountState` and `AccountAuditEvent` are your records and `AppJson` your source-generated `JsonSerializerContext`. The message carries what the SIEM needs, in your own event shape. It is not the audit row: `created_at` and `id` are stamped by the database and are not known before commit.

Publish after the business writes and the audit append, so the message is the transaction's last write.

## EF Core

With a transaction the context began, use the `DbContext` overloads of both blocks before `CommitAsync`:

<!-- snippet: siem-efcore -->
```csharp
await using var transaction = await db.Database.BeginTransactionAsync(ct);

// Business writes, then SaveChangesAsync.

await auditWriter.AppendAsync(db, entry, ct);
await outboxPublisher.PublishAsync(db, message, ct);

await transaction.CommitAsync(ct);
```

`AppendAsync(DbContext, …)` comes from `Pernix.AuditTrail.EntityFrameworkCore` and `PublishAsync(DbContext, …)` from `Pernix.OutboxRelay.Client.EntityFrameworkCore`. Each writes in the context's current EF transaction. Bypassed commits and their residual gaps apply to each block separately: [EF Core](efcore.md#residual-gaps-bypassed-commits).

## What this recipe does not give

- No delivery guarantee beyond the relay's own. The audit row commits whether or not the SIEM ever receives the message.
- No replay of existing audit rows. Rows written before you started publishing are read with `IAuditTrailReader` and shipped by your own tooling.
- No redaction of shipped messages. `<prefix>_redact` changes audit rows only. Keep personal data out of the message or handle erasure in the SIEM: [Redaction](redaction.md).
