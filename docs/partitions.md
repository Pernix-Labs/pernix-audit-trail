# Partitions

The audit table is partitioned by month on `created_at` and ships no default partition. An insert whose `created_at` month has no partition fails, and the caller's transaction cannot commit its business write. A missing partition is an outage of every audited write path. The package never creates partitions itself: the adopter runs the helper from a migration or a scheduler and alerts on headroom.

`<prefix>` is the `namePrefix` given to `AuditTrailSchema.Scripts`, by default the table name. Mandatory script `V002` creates the functions below in the table's schema. Examples on this page use table `audit.audit_trail` and the default prefix.

## Functions

| Function | Returns | Behaviour |
|---|---|---|
| `<prefix>_create_partitions(months_ahead integer)` | Number of partitions created | Creates the missing monthly partitions for the current UTC month and the next `months_ahead` months. `months_ahead` is 0 to 120. NULL or a value outside that range raises SQLSTATE `22023`. |
| `<prefix>_partition_headroom()` | Months covered | Read-only. Counts consecutive months after the current UTC month that have a partition. Stops at 1200 and returns 1200 when coverage goes further. |
| `<prefix>_month_covered(month_start timestamptz)` | `boolean` | Whether one partition's bounds cover the whole month starting at `month_start`. Used by both functions above. |

`<prefix>_create_partitions` and `<prefix>_partition_headroom` use the database clock (`now()`). `<prefix>_month_covered` takes its month as an argument and never reads the clock. All three run with `TimeZone = 'UTC'`.

`<prefix>_create_partitions`:

- Names each partition `<prefix>_yyyy_MM` (lower case), in the parent table's schema, bounded `FOR VALUES FROM ('<month start>') TO ('<next month start>')`.
- Leaves existing partitions unchanged, including adopter partitions that span several months. Coverage is read from partition bounds, not names.
- Adds the statement trigger `<prefix>_no_truncate` to each partition it creates when immutability `V001` is installed. Statement triggers are not cloned to partitions, so a partition created or attached outside the helper lacks it until the adopter reruns the `DO` block of immutability `V001`.
- Must run as the table owner: creating a partition needs ownership of the parent and takes a brief `ACCESS EXCLUSIVE` lock on it. Run it ahead, off-peak and with a `lock_timeout`.

```sql
SET lock_timeout = '5s';
SELECT audit.audit_trail_create_partitions(3);
```

## Alerting on headroom

Keep `N` months ahead, with `N` at least 1. Recipe:

1. A scheduled job, running as the table owner, calls `SELECT <prefix>_create_partitions(N);` daily or weekly.
2. A monitoring query calls `SELECT <prefix>_partition_headroom();` on a schedule.
3. Alert when the result is below `N`. A result of 0 means next month has no partition. The current month is not counted, so check it is covered too when the job has never run: `SELECT <prefix>_month_covered(date_trunc('month', now()));`.

```sql
-- Monitoring query. Alert when headroom < 3.
SELECT audit.audit_trail_partition_headroom() AS headroom;
```

## Missing partition error

| Path | Error |
|---|---|
| `PostgreSqlAuditTrailWriter.AppendAsync` and `AppendEnlistedAsync` | `AuditPartitionMissingException` |
| EF Core integration (`Pernix.AuditTrail.EntityFrameworkCore`) | `AuditPartitionMissingException` from the commit |
| `<prefix>_redact` record row | The PostgreSQL error, unwrapped. The call changes nothing. |

`AuditPartitionMissingException`:

| Member | Value |
|---|---|
| Base type | `DbException` |
| `Table` | The `AuditTable` the insert targeted |
| `IsTransient` | `false`. Retrying the same insert fails until a covering partition exists. |
| `InnerException` | The provider `Npgsql.PostgresException` |
| `Message` | Names the table and the partition functions. Never contains `created_at` or other field values. |

The PostgreSQL transaction is aborted, so the business writes in it roll back. Create the partition, then retry the whole unit of work in a new transaction.

## Application clock and database clock

The writer stamps `created_at` from the application clock (`TimeProvider`). The helper and headroom use the database clock. Near a month boundary the two can disagree: an application clock a few seconds ahead writes rows for a month the database still considers next month. With `N` of 0 that month may have no partition. Keeping `N` at least 1 absorbs the skew.

## Partitions the functions do not count

`<prefix>_month_covered` reads bounds of the form `FOR VALUES FROM ('<value>') TO ('<value>')`. A partition bounded by `MINVALUE` or `MAXVALUE` does not have that form, so it is not counted, even though PostgreSQL routes rows into it. Headroom then reports fewer months than are covered, and `<prefix>_create_partitions` tries to create a partition that overlaps it, which PostgreSQL rejects. Use literal timestamp bounds instead. A bound `TO ('infinity')` is a literal and is counted: headroom returns 1200.

## Retention

Retention is a partition operation run by adopter tooling:

```sql
ALTER TABLE audit.audit_trail DETACH PARTITION audit.audit_trail_2024_01;
DROP TABLE audit.audit_trail_2024_01;
```

The immutability scripts do not block `DETACH PARTITION` or `DROP TABLE` of a partition. They are the sanctioned retention path. Both need table ownership, which the app role does not have. Dropping a partition removes every row in it, redaction record rows included.
