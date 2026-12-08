---
status: approved
createdAt: 2026-12-08T21:05:07Z
updatedAt: 2026-12-08T21:09:53Z
approvedAt: 2026-12-08T21:09:53Z
---

# Design: PostgreSQL writer and schema scripts (Pernix.AuditTrail.PostgreSql, write side)

**Spec ID:** 2026-12-08-postgresql-writer
**Requirements:** [requirements.md](./requirements.md)

## Overview

Fill write side of `src/Pernix.AuditTrail.PostgreSql`. Namespace `Pernix.AuditTrail.PostgreSql`, target `net8.0`, refs: core, Npgsql `8.0.3` floor, DI abstractions `8.0.0` floor. No new package.

Public surface:
- `AuditTable` (validated table text), `PostgreSqlAuditTrailWriter : IAuditTrailWriter`.
- `AuditNulCharacterException`, `AuditPartitionMissingException` (named errors).
- `AuditTrailSchema` (`Version`, `ImmutabilityVersion`, `Scripts`, `ImmutabilityScripts`, `PrivilegesScript`), `AuditSchemaScript` record.
- `PostgreSqlAuditTrailServiceCollectionExtensions` (`AddPostgreSqlAuditTrailWriter`, `AddKeyedPostgreSqlAuditTrailWriter`).

SQL: 2 mandatory scripts, 1 immutability script, 1 privileges template, embedded. Rendered copies committed under `docs/schema/postgresql/`.

## Probe findings (PostgreSQL 13, Npgsql 8.0.3, throwaway container, 2026-12-08)

Ran before design to pin provider behavior. Not repo code.
- **F1.** `NpgsqlParameter<ReadOnlyMemory<byte>> { NpgsqlDbType = Jsonb }` accepted on 8.0.3. Bytes sent as-is (version-prefixed binary jsonb). No transcode, no copy. Absent (`DBNull`) and `null` literal read back as SQL `NULL` vs `jsonb 'null'`.
- **F2.** Insert with no covering partition: `PostgresException`, `SqlState 23514`, `ConstraintName null`, `TableName` = parent relation name. Message `no partition of relation "…" found for row`. Detail (holds key value) redacted by Npgsql unless `Include Error Detail`.
- **F3.** `BEFORE UPDATE OR DELETE … FOR EACH ROW` on partitioned parent works on PG 13 and is cloned to partitions (incl. later ones). `BEFORE TRUNCATE … FOR EACH STATEMENT` on parent is **not** cloned: `TRUNCATE <partition>` succeeded. Per-partition truncate trigger required (drives D7).
- **F4.** `pg_get_expr(relpartbound)` renders bounds in session `TimeZone`. Parsing back in same session round-trips. Functions pin `TimeZone = 'UTC'` (D6).
- **F5.** `jsonb` `\u0000` fails `22P05`, not `22021`. Guard pre-empts both.
- **F6.** `DETACH PARTITION` then `DROP TABLE` succeed with both triggers installed (Req 10 AC5).
- **F7.** `OWNED BY parent.id` on partitioned table accepted. `COLLATE "C"` columns inside PK/partitioned table accepted.

## Code Reuse Analysis

Copy from `pernix-outbox-relay/client/src` (Principle 3: copy, never reference).

### Existing Components to Leverage
- **`OutboxTable`** → `AuditTable`: `Parse`, `Schema`, `Name`, `ToString`, R/T reserved keyword set, 63-char part rule. Verbatim except names and messages. Identifier/keyword logic moved to internal `Identifier` (reused by prefix and role validation).
- **`PostgreSqlOutboxPublisher`** → `PostgreSqlAuditTrailWriter`: SQL built in ctor, positional `$n` params, `AsNpgsqlTransaction`, `ConnectionOf` (completed-transaction check via `IsolationLevel` getter, Req 2 AC8), `AsEnlistedConnection` (type, `Transaction.Current`, `State` order), `NpgsqlBatch` per list, typed `NpgsqlParameter<T>`, `DBNull` param for null.
- **`PostgreSqlOutboxSchema`** → `AuditTrailSchema` + internal `SqlTemplates`: embedded-resource load, `Vnnn__name.sql` regex, comment strip, one-pass token render, longest-suffix computation, prefix messages incl. "(defaulted from the table name)".
- **`OutboxSchemaScript`** → `AuditSchemaScript(int Version, string Name, string Sql)`.
- **`PostgreSqlOutboxServiceCollectionExtensions`** → registration shape, parse at call time.
- **`FlywaySnippetTests` / `SchemaSnippets.CheckFlyway`** → committed-scripts test (Req 11), message starts with file name.
- **Core**: `IAuditTrailWriter` XML docs (inherit via `<inheritdoc/>` plus writer-specific remarks), `AllocationTests` pattern (`GC.GetAllocatedBytesForCurrentThread`, warm-ups, non-parallel collection) for guard.
- **Test infra**: `PostgreSqlFixture` (`postgres:17.11`), `TestContainer`. Kept unchanged.

### Rejected reuse
- **Outbox `IDENTITY` column**: partitioned identity needs PG 17. Q1 ruling: sequence default.
- **Outbox `created_at DEFAULT now()`**: Req 4 AC5 forbids DB clock.
- **`Microsoft.Extensions.TimeProvider.Testing`**: not in `Directory.Packages.props`. Tests use 10-line `FixedTimeProvider : TimeProvider`.
- **`Microsoft.Extensions.DependencyInjection` (container) in tests**: not in props. Registration tests read `ServiceDescriptor` and invoke factory with stub `IServiceProvider`.

### Integration Points
- **Core `IAuditTrailWriter`**: implemented. `AuditSnapshot.Utf8Json` sent as `jsonb` bytes (F1). Core guarantees well-formed JSON (`FromUtf8` validates, `Json<T>` serializer output) → NUL guard relies on it (D4).
- **P4 reader**: reads `before`/`after` bytes into `AuditDiff.CompareUtf8` (NG1). Indexes below serve it.
- **P5 EF**: consumes `IAuditTrailWriter` only.
- **P6 redaction**: replaces `<prefix>_reject_change()` (D8).
- **Adopter migration tool**: applies `Scripts`, `ImmutabilityScripts`, `PrivilegesScript` text. Calls `<prefix>_create_partitions(n)` from migration or scheduler.

## Architecture

```mermaid
graph TD
    subgraph Package
        DI[ServiceCollectionExtensions] -->|AuditTable.Parse| W[PostgreSqlAuditTrailWriter]
        DI -->|container TimeProvider, TryAdd System| W
        W --> T[AuditTable]
        W --> G[NulGuard internal]
        G -->|throws| NE[AuditNulCharacterException]
        W -->|23514 + no constraint| PE[AuditPartitionMissingException]
        S[AuditTrailSchema] --> ST[SqlTemplates internal]
        S --> T
        ST --> R[(embedded Sql/*.sql)]
        T --> I[Identifier internal]
        S --> I
    end
    subgraph Database objects rendered by prefix p
        TBL["table: RANGE(created_at), PK(created_at,id)"]
        SEQ[p_id_seq] --> TBL
        FN1["p_create_partitions(int)"] -->|CREATE PARTITION OF| TBL
        FN2["p_partition_headroom()"] --> FN0["p_month_covered(timestamptz)"]
        FN1 --> FN0
        TRF["p_reject_change() (opt-in)"] --> TRR[p_no_update_delete row trigger]
        TRF --> TRT[p_no_truncate stmt trigger, parent + each partition]
    end
    W -->|INSERT, NpgsqlBatch| TBL
```

Write call sequence (all four members):
1. Null guards (`ArgumentNullException`).
2. Type/state guards: `AsNpgsqlTransaction` + `ConnectionOf`, or `AsEnlistedConnection`.
3. List: `Count == 0` → return.
4. Validate pass over all entries: null element (`ArgumentException`, `entries[i]`), `NulGuard` per string column and snapshot. Nothing built yet.
5. `ct.ThrowIfCancellationRequested()`.
6. `now = timeProvider.GetUtcNow().UtcDateTime` once.
7. Build `NpgsqlCommand` (single) or `NpgsqlBatch` (list), execute.
8. `catch (PostgresException e) when (IsMissingPartition(e))` → `AuditPartitionMissingException`. All else propagates.

### Modular Design Principles
- One public type per file. Internal helpers one concern each: `Identifier`, `AuditColumns`, `NulGuard`, `SqlTemplates`.
- No mutable state after construction. Static readonly: templates, suffix length, keyword set.
- SQL source: `src/Pernix.AuditTrail.PostgreSql/Sql/`, one file per script (Req 7 AC9). Single source; committed rendered files are test-checked copies, not sources.

## Components and Interfaces

### AuditTable (public, `AuditTable.cs`)
- **Purpose:** validated `name` or `schema.name` (Req 1 AC1).
- **Interfaces:** `readonly struct AuditTable`; `static AuditTable Parse(string text)`; `string? Schema`; `string Name` (empty on default); `override string ToString()` (empty on default).
- **Validation:** null/empty, part grammar `[A-Za-z_][A-Za-z0-9_]*`, part ≤ 63, R/T reserved keyword → `ArgumentException(paramName: "text")`. Message names the text (config, not audit data).
- **Reuses:** `OutboxTable` verbatim.

### Identifier (internal, `Identifier.cs`)
- `IsValidPart(ReadOnlySpan<char>)`, `IsReserved(string)`, keyword `FrozenSet` (OrdinalIgnoreCase). Used by `AuditTable`, prefix check, role check.

### PostgreSqlAuditTrailWriter (public, `PostgreSqlAuditTrailWriter.cs`)
- **Purpose:** Req 1–5.
- **Interfaces:**
  ```csharp
  public sealed class PostgreSqlAuditTrailWriter : IAuditTrailWriter
  {
      public PostgreSqlAuditTrailWriter(AuditTable table, TimeProvider timeProvider);
      public AuditTable Table { get; }
      // 4 IAuditTrailWriter members, <inheritdoc/> + remarks.
  }
  ```
- **Ctor:** `table.ToString().Length == 0` → `ArgumentException(nameof(table))`. `timeProvider` null → `ArgumentNullException`. Builds one string:
  `INSERT INTO {table} (subject_type, subject_id, action, actor_id, actor_type, on_behalf_of, scope, correlation_id, source, state_schema, description, comment, before, after, created_at) VALUES ($1, …, $15)`. No `RETURNING` (Req 4 AC6).
- **Parameters per row (15, fixed order, `AuditColumns` constants):**

  | # | Column | Npgsql | Source |
  |---|---|---|---|
  | 1–4 | `subject_type`, `subject_id`, `action`, `actor_id` | `NpgsqlParameter<string>` `Text` | required fields |
  | 5–9, 11, 12 | `actor_type`, `on_behalf_of`, `scope`, `correlation_id`, `source`, `description`, `comment` | `NpgsqlParameter<string>` `Text`, or `NpgsqlParameter { Text, DBNull }` | optional |
  | 10 | `state_schema` | `NpgsqlParameter<int>` `Integer` | `StateSchema` |
  | 13, 14 | `before`, `after` | `NpgsqlParameter<ReadOnlyMemory<byte>>` `Jsonb` (F1), or `{ Jsonb, DBNull }` when slot null | `Utf8Json` |
  | 15 | `created_at` | `NpgsqlParameter<DateTime>` `TimestampTz` | `now` (Kind `Utc`) |

  `UtcDateTime` instead of `DateTimeOffset`: Npgsql rejects non-zero offsets, and a custom `TimeProvider` could return one.
- **Single entry:** `new NpgsqlCommand(sql, connection, transaction)` (enlisted: no transaction arg), `ExecuteNonQueryAsync(ct)`.
- **List:** `new NpgsqlBatch(connection, transaction)`, one `NpgsqlBatchCommand(sql)` per entry, list order. Statements run in order, sequence `nextval` per row → `id` ascending in list order (Req 2 AC2).
- **No explicit `Prepare()`** (D11): would cost a round trip per connection. Fixed SQL text built once in ctor, so Npgsql auto-prepare (`Max Auto Prepare`) applies when adopter enables it. Matches outbox. Cites the `pernix-architecture` ADR 0001 point 3 clarification (fixed SQL text, no explicit `Prepare()`, auto-prepare is the adopter's opt-in). XML remarks may cite it.
- **Missing partition:** `IsMissingPartition(e) = e.SqlState == PostgresErrorCodes.CheckViolation && e.ConstraintName is null && string.Equals(e.TableName, Table.Name, OrdinalIgnoreCase)` (F2). Shipped DDL has no CHECK constraints. Adopter CHECKs carry a name, so never match. OrdinalIgnoreCase: unquoted names fold to lower case.
- **Unavoidable allocations per call:** command or batch, one `NpgsqlBatchCommand` per row, 15 `NpgsqlParameter` per row, async state machine. No SQL build, no snapshot copy, no UTF-8→string transcode, no LINQ.
- **Dependencies:** Npgsql, `System.Transactions` (`Transaction.Current`), core.

### NulGuard (internal, `NulGuard.cs`)
- **Purpose:** Req 5. Zero allocation on pass.
- **Interfaces:** `static void Check(AuditEntry entry, string paramName, int index)`.
- **String columns (12):** `value.AsSpan().IndexOf('\0')` (vectorized). Hit → throw with char offset.
- **Snapshots:** forward scan of `Utf8Json.Span`:
  ```
  i = 0
  while ((k = span[i..].IndexOf((byte)'\\')) >= 0):
      p = i + k
      if span[p+1] == 'u' && span[p+2..p+6] == "0000"u8: throw at byte p
      i = p + 2          // skip escape pair: "\\u0000" → "\\" consumed, "u0000" plain text
  ```
  Valid because well-formed JSON has `\` only inside strings/names and every `\` opens a 2-char escape (D4). Raw `0x00` byte cannot occur (validator/serializer rejects unescaped control chars). Hex digits `0000` have no case variants.
- **Order:** columns in Req 4 AC1 order, then `before`, `after`. First hit throws.

### AuditNulCharacterException (public, `AuditNulCharacterException.cs`)
- `sealed class : ArgumentException`. `ParamName` = `entry` or `entries`.
- Props: `string Column` (`subject_id`, `before`, …), `int Index` (-1 for single-entry overloads), `int Offset`.
- Message: `Column 'subject_id' of entries[3] contains U+0000 at char offset 5. PostgreSQL text and jsonb cannot store it.` Snapshot form: `… at byte offset 41 (escape \u0000) …`. No values (Req 5 AC3).

### AuditPartitionMissingException (public, `AuditPartitionMissingException.cs`)
- `sealed class : DbException` (D3). `InnerException` = provider `PostgresException`. `IsTransient` false.
- Prop: `AuditTable Table`.
- Message: `No partition of 'sales.audit_trail' covers created_at of the inserted row. Create partitions ahead with the <prefix>_create_partitions(months_ahead) function from AuditTrailSchema.Scripts, and alert on <prefix>_partition_headroom(). The transaction cannot commit.` No `created_at` value (Req 8 AC5).

### AuditSchemaScript (public, `AuditSchemaScript.cs`)
- `sealed record AuditSchemaScript(int Version, string Name, string Sql)`.

### AuditTrailSchema (public static, `AuditTrailSchema.cs`)
- **Interfaces:**
  ```csharp
  public static class AuditTrailSchema
  {
      public static int Version { get; }               // 2
      public static int ImmutabilityVersion { get; }   // 1
      public static IReadOnlyList<AuditSchemaScript> Scripts(AuditTable table, string? namePrefix = null);
      public static IReadOnlyList<AuditSchemaScript> ImmutabilityScripts(AuditTable table, string? namePrefix = null);
      public static string PrivilegesScript(AuditTable table, string appRole, string? namePrefix = null);
  }
  ```
- **Validation (all accessors):** default table → `ArgumentException(nameof(table))`. Prefix default `table.Name`. Prefix grammar or length > `63 − LongestSuffix` → `ArgumentException(nameof(namePrefix))`, never truncate. `appRole`: null → `ArgumentNullException`. Grammar, ≤ 63, R/T keyword, or `public` (case-insensitive: `GRANT … TO public` grants everyone) → `ArgumentException(nameof(appRole))`.
- **Return:** new array per call (Req 7 AC1). `PrivilegesScript` returns `string`: role-bound, re-runnable, unversioned.
- XML docs: outage risk of missing partitions + headroom function (Req 8 AC8), integrity statement (append-only for app role, not tamper-evident against owner), role name folds to lower case (unquoted).
- XML docs on `ImmutabilityScripts`: `ALTER TABLE … DETACH PARTITION` and `DROP TABLE <partition>` are not blocked by the immutability triggers. This is the sanctioned retention path (D10, F6).

### SqlTemplates (internal, `SqlTemplates.cs`)
- Loads embedded resources under three logical prefixes: `…Sql.Mandatory.`, `…Sql.Immutability.`, `…Sql.Privileges.`. `Vnnn__name.sql` regex for first two. Comment strip (`--` to EOL), trim. Throws `InvalidOperationException` on bad file name or empty set (outbox).
- **Tokens (one regex pass, alternation):**

  | Token in template | Rendered | Use |
  |---|---|---|
  | `audit_schema.` | `<schema>.` or empty | sequence, function names (schema-qualified objects) |
  | `audit_trail_` (not preceded by identifier char) | `<prefix>_` | index, constraint, trigger, function, sequence, partition name base |
  | `audit_trail` (whole word) | table text | table references, `'…'::regclass` literals |
  | `audit_app_role` | role | privileges only |

  Inside `$$` bodies tokens render identically (they are text).
- **LongestSuffix:** max identifier-char run after each `audit_trail_` token across all templates, and ≥ 8 (`yyyy_MM` partition suffix built at runtime). Current longest: `_partition_headroom` (19) → max prefix 44.
- Unit tests: no `--` inside literals, no stray `audit_trail` after render, every template name matches regex.

### PostgreSqlAuditTrailServiceCollectionExtensions (public static)
- `AddPostgreSqlAuditTrailWriter(this IServiceCollection services, string table)`.
- `AddKeyedPostgreSqlAuditTrailWriter(this IServiceCollection services, object key, string table)`.
- `services` null → `ArgumentNullException`. `key` null → `ArgumentNullException`. `AuditTable.Parse(table)` at call (Req 6 AC2).
- Both methods call `services.TryAddSingleton(TimeProvider.System)` (`Microsoft.Extensions.DependencyInjection.Extensions`, abstractions package), then `AddSingleton<IAuditTrailWriter>(sp => new PostgreSqlAuditTrailWriter(parsed, sp.GetRequiredService<TimeProvider>()))`. Keyed: `AddKeyedSingleton<IAuditTrailWriter>(key, (sp, _) => …)` with the same resolve. Factory needed for container `TimeProvider` (Req 6 AC3). Abstractions-only APIs (`TryAddSingleton`, `ServiceProviderServiceExtensions.GetRequiredService<T>`, keyed `AddKeyedSingleton` in 8.0.0).
- **Clock ordering (D12):** the package never overrides the adopter's clock.
  - Adopter registers `TimeProvider` before ours: `TryAddSingleton` sees an existing `TimeProvider` descriptor and is a no-op. Adopter's clock resolves.
  - Adopter registers with `Add*` after ours: two descriptors exist. The adopter's is the last registration, and `GetRequiredService<TimeProvider>` returns the last one. Adopter's clock resolves.
  - Adopter uses `TryAdd*` after ours: theirs is a no-op, `TimeProvider.System` resolves. Standard `TryAdd` semantics, stated in XML docs.
  - No adopter registration: `TimeProvider.System` resolves.

## Data Models

### V001__create_audit_trail.sql (mandatory)
```sql
CREATE SEQUENCE audit_schema.audit_trail_id_seq AS bigint;
CREATE TABLE audit_trail (
    id             bigint      NOT NULL DEFAULT nextval('audit_schema.audit_trail_id_seq'::regclass),
    created_at     timestamptz NOT NULL,
    subject_type   text COLLATE "C" NOT NULL,
    subject_id     text COLLATE "C" NOT NULL,
    action         text        NOT NULL,
    actor_id       text        NOT NULL,
    actor_type     text,
    on_behalf_of   text,
    scope          text,
    correlation_id text,
    source         text,
    state_schema   integer     NOT NULL,
    description    text,
    comment        text,
    before         jsonb,
    after          jsonb,
    CONSTRAINT audit_trail_pkey PRIMARY KEY (created_at, id)
) PARTITION BY RANGE (created_at);
ALTER SEQUENCE audit_schema.audit_trail_id_seq OWNED BY audit_trail.id;
CREATE INDEX audit_trail_subject_idx      ON audit_trail (subject_type, subject_id, created_at, id);
CREATE INDEX audit_trail_subject_type_idx ON audit_trail (subject_type, created_at, id);
CREATE INDEX audit_trail_scope_idx        ON audit_trail (scope, created_at, id);
```
- Time window and global order: PK. No CHECK constraints (core validates; keeps F2 discrimination exact). No default partition (Q2).
- `subject_idx` serves exact and prefix (`subject_type = $1 AND subject_id >= $2 AND subject_id < $3`, byte order under `"C"`) reads.

### V002__partition_functions.sql (mandatory)
All three: `SET TimeZone = 'UTC'` (F4), `SECURITY INVOKER`, no `search_path` pin (unqualified table resolves at call, same as apply).
- `audit_schema.audit_trail_month_covered(month_start timestamptz) RETURNS boolean`, `STABLE`, SQL: exists partition of `'audit_trail'::regclass` (via `pg_inherits`) whose parsed bound `FROM ('a') TO ('b')` satisfies `a ≤ month_start AND b ≥ month_start + 1 month`. MINVALUE/MAXVALUE bounds don't parse → not counted. Adopter multi-month partitions count.
- `audit_schema.audit_trail_partition_headroom() RETURNS integer`, `STABLE`, plpgsql: m = next UTC month, count while covered. Read-only (Req 8 AC3).
- `audit_schema.audit_trail_create_partitions(months_ahead integer) RETURNS integer`, `VOLATILE`, plpgsql:
  1. `months_ahead` null or outside `0..120` → `RAISE … ERRCODE 'invalid_parameter_value'`.
  2. `LOCK TABLE audit_trail IN SHARE UPDATE EXCLUSIVE MODE`: serializes concurrent helpers, compatible with inserts (`ROW EXCLUSIVE`). Second run waits, then re-checks.
  3. For k in 0..months_ahead: m = `date_trunc('month', now()) + k months`. If not `month_covered(m)`: `EXECUTE format('CREATE TABLE %I.%I PARTITION OF %s FOR VALUES FROM (%L) TO (%L)', parent_schema, 'audit_trail_' || to_char(m, 'YYYY_MM'), 'audit_trail'::regclass, m, m + 1 month)`.
  4. If parent has trigger `audit_trail_no_truncate`: create same-named `BEFORE TRUNCATE FOR EACH STATEMENT` trigger on new partition, function from parent trigger's `tgfoid::regproc` (Req 8 AC7, F3).
  5. Return count created. Existing partitions untouched (Req 8 AC2).
- Caller: table owner (`CREATE … PARTITION OF` needs parent ownership). App role calling it fails on privilege. `CREATE … PARTITION OF` takes `ACCESS EXCLUSIVE` on parent briefly: XML docs recommend running ahead (N ≥ 1) off-peak with `lock_timeout`.
- Clock: helper uses DB `now()`, writer uses app clock. N ≥ 1 absorbs month-boundary skew. Doc.

### Immutability V001__reject_changes.sql (opt-in, own sequence)
```sql
CREATE FUNCTION audit_schema.audit_trail_reject_change() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'audit rows are append-only: % on % rejected', TG_OP, TG_TABLE_NAME
        USING ERRCODE = 'restrict_violation';
END $$;
CREATE TRIGGER audit_trail_no_update_delete BEFORE UPDATE OR DELETE ON audit_trail
    FOR EACH ROW EXECUTE FUNCTION audit_schema.audit_trail_reject_change();
CREATE TRIGGER audit_trail_no_truncate BEFORE TRUNCATE ON audit_trail
    FOR EACH STATEMENT EXECUTE FUNCTION audit_schema.audit_trail_reject_change();
-- DO block: same truncate trigger on every existing partition of 'audit_trail'::regclass lacking it.
```
- Named error: SQLSTATE `23001`, message prefix `audit rows are append-only` (probed, F3). INSERT unaffected.
- `DETACH PARTITION` and `DROP` of a partition are not blocked (F6). This is the sanctioned retention path (D10). XML docs and guide state it.
- Gap: partition created outside helper (manual `CREATE … PARTITION OF` / `ATTACH`) lacks truncate trigger until adopter reruns the DO block. XML docs + guide (P7) name it.
- Not tamper-evident: owner can drop/disable trigger, superuser can set `session_replication_role`. Stated in XML docs.

### Privileges grant_app_role.sql
```sql
DO $$ BEGIN EXECUTE format('GRANT USAGE ON SCHEMA %I TO audit_app_role',
    (SELECT n.nspname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.oid = 'audit_trail'::regclass)); END $$;
REVOKE ALL ON audit_trail FROM audit_app_role;
GRANT SELECT, INSERT ON audit_trail TO audit_app_role;
GRANT USAGE ON SEQUENCE audit_schema.audit_trail_id_seq TO audit_app_role;
```
- Schema resolved from catalog: covers unqualified table. `REVOKE ALL` first → role ends with INSERT + SELECT only (G4). No partition grants → direct partition UPDATE/DELETE/TRUNCATE denied `42501` (Req 9 AC3).
- Not `REVOKE … FROM PUBLIC` on functions: helper fails without ownership anyway, headroom is harmless read.

### Committed rendered scripts (Req 11)
`docs/schema/postgresql/`, reference table `audit.audit_trail`, default prefix, role `audit_app`:
- `V001__create_audit_trail.sql`, `V002__partition_functions.sql`, `immutability/V001__reject_changes.sql`, `privileges.sql`.

## Decisions

- **D1.** Validated table type `AuditTable` (copy of `OutboxTable`), not raw string in ctor. Req 1 AC1 "validated table value". DI takes string, parses.
- **D2.** Two mandatory scripts: V001 table+sequence+indexes, V002 partition functions. Lets later `Vnnn` replace functions without touching table script. `Version = 2`.
- **D3.** `AuditPartitionMissingException : DbException`. Adopter `catch (DbException)` around DB work keeps catching it. Alternative `InvalidOperationException` hides it from DB-error handling. Approved by Pernix Architect ruling 1 (API agreed as designed).
- **D4.** NUL guard relies on core's well-formed-JSON guarantee; no `Utf8JsonReader` pass. Single `IndexOf` scan, zero allocation.
- **D5.** `AuditNulCharacterException : ArgumentException`: bad argument content, consistent with Req 2 AC6 element guard.
- **D6.** Partition coverage by parsed bounds, not by name. Robust to adopter-made partitions. `SET TimeZone = 'UTC'` on functions makes month math and bound parsing session-independent.
- **D7.** Truncate trigger copied to each partition by immutability script (existing) and helper (new). Required by F3.
- **D8 (G5, Req 10 AC6).** P6 redaction path, not built. P3 fixes trigger function `<schema>.<prefix>_reject_change() RETURNS trigger`, no arguments, shared by both triggers. P6 ships additive immutability `Vnnn`: `CREATE OR REPLACE FUNCTION <prefix>_reject_change()` admitting `TG_OP = 'UPDATE'` only when `current_user` is the redaction role (true only inside `SECURITY DEFINER` `<prefix>_redact(…)` owned by that role) and only `before`/`after` differ (`OLD` vs `NEW` on other columns). Redaction role gets column `UPDATE (before, after)`, is never the app role, app role never a member. `<prefix>_redact` inserts a new row recording the redaction. DELETE and TRUNCATE stay rejected. No `DISABLE TRIGGER`, no `session_replication_role`, no trigger drop. Exact signature of `<prefix>_redact` is P6's.
- **D9.** Non-DB tests (Req 6, Req 7 AC1–4/10, Req 11, guard allocation) live in existing `Pernix.AuditTrail.PostgreSql.Integration.Tests`. No new test project.
- **D10 (Architect ruling 1).** DETACH and DROP of a partition are the sanctioned retention path and are not blocked by the immutability scripts. Changed: `ImmutabilityScripts` XML docs and the immutability section state it explicitly. No DDL change.
- **D11 (Architect ruling 2).** Fixed SQL text built once, no explicit `Prepare()`, Npgsql auto-prepare when the adopter enables it. The Architect adds this clarification to `pernix-architecture` ADR 0001 point 3. Changed: writer section cites it. No code change.
- **D12 (Architect ruling 1).** DI resolves `TimeProvider` from the container and only `TryAdd`s `TimeProvider.System`, never overriding the adopter's clock. Changed: registrations call `TryAddSingleton(TimeProvider.System)` and resolve `GetRequiredService<TimeProvider>()`, replacing `GetService<TimeProvider>() ?? TimeProvider.System`. Ordering stated in the extensions section. `RegistrationTests` updated.
- **D13 (Architect ruling 3, resolves Q1).** P7 owns the floor matrix (PG 13, Npgsql 8.0.3). P3 adds no `postgres:13` CI leg. Probe F1–F7 is the P3 evidence for the floors.

## Error Handling

### Error Scenarios
1. **Guard failure (null, type, completed transaction, no scope, closed connection, null element, NUL):** thrown before any command built. Caller's transaction untouched (NFR Reliability).
2. **Cancellation before send:** `OperationCanceledException`, nothing sent. During send: Npgsql behavior, caller decides transaction fate.
3. **No partition for `created_at`:** `AuditPartitionMissingException`, inner `PostgresException`. PG transaction aborted → business write cannot commit (fail closed).
4. **Any other DB error** (privilege, trigger `23001`, connection): propagates unwrapped (NG8).
5. **Script misuse:** bad table/prefix/role → `ArgumentException` naming parameter. Helper bad N → `22023`. Overlapping adopter partition → `CREATE TABLE` error surfaces from helper.

## Testing Strategy

Fixture: existing `PostgreSqlFixture` (`postgres:17.11`). Each test class creates a unique schema, applies DDL only via `AuditTrailSchema` + helper (Req 12 AC1). `FixedTimeProvider` for clock. Delete `ScaffoldTests.cs`.

### Unit (no container, same project)
- `AuditTableTests`: grammar, length, keywords, default (Req 1 AC1–2).
- `SchemaScriptsTests`: order, `Vnnn__name`, new list per call, prefix default/grammar/length (44 ok, 45 throws), default table, role rules incl. `public`, `Version`/`ImmutabilityVersion`, no unrendered token (Req 7 AC1–4, AC7, AC10, Req 9 AC4).
- `RegistrationTests`: descriptor singleton/keyed, invalid table throws at call, null key (Req 6). Clock (D12): empty collection → one `TimeProvider` descriptor, singleton, instance `TimeProvider.System`. Adopter `TimeProvider` registered first → it stays the only `TimeProvider` descriptor (TryAdd no-op). Factory invoked with stub `IServiceProvider` returning a `FixedTimeProvider` → writer uses that clock (adopter clock kept). Both plain and keyed methods.
- `NulGuardTests` + `NulGuardAllocationTests`: `\u0000` in value and member name, `\\u0000` accepted, `\\\u0000` rejected, string NUL each column, message has column/index/offset not value, zero bytes allocated on pass (Req 5).
- `CommittedScriptsTests`: each file equals render byte for byte, one flipped byte fails naming file, package script without file fails (Req 11).

### Integration
- `TransactionWriteTests`: single, list (id order, shared `created_at`), empty list no DB call, all guards, completed transaction (commit and rollback), non-Npgsql transaction, cancellation, absent vs `null` snapshot, column mapping round-trip, failed audit insert rolls back business write (Req 1 AC4–5, Req 2, Req 4, Req 12 AC2–3).
- `EnlistedWriteTests`: same under `TransactionScope` (`AsyncFlowOption.Enabled`), no scope, closed connection, non-Npgsql connection, rollback (Req 3).
- `NulRejectionTests`: snapshot and text NUL in list → no row of list inserted (Req 5 AC5).
- `SchemaApplyTests`: catalog asserts partitioning, PK, `COLLATE "C"`, index columns, names start with prefix (Req 7 AC5–7).
- `PartitionTests`: helper current+N, idempotent rerun same/smaller N, headroom before/after, row lands in month partition (`tableoid`), uncovered month → named error + inner + business rollback (Req 8, Req 12 AC4).
- `ImmutabilityTests`: UPDATE/DELETE/TRUNCATE on parent and partition rejected `23001`, partition created by helper after install also protected, INSERT ok, DETACH+DROP ok (Req 10, Req 8 AC7).
- `PrivilegesTests`: test-created role: INSERT ok (sequence USAGE), SELECT ok, UPDATE/DELETE/TRUNCATE on parent and partition `42501` without trigger (Req 9).

### End-to-End Testing
None in P3. Benchmarks P7.

## Risks

- **R1.** CI runs PG 17.11 and Npgsql 10.0.3 (central version) only. PG 13 and Npgsql 8.0.3 behavior rests on probe F1–F7 until P7, which owns the floor matrix (D13).
- **R2.** Bound parsing (D6) depends on `pg_get_expr` text shape `FOR VALUES FROM ('…') TO ('…')`, stable since PG 10. Integration test pins it on 17.
- **R3.** `before`, `after`, `comment`, `source`, `action` are non-reserved keywords: legal unquoted as columns. Integration tests cover.

## Open questions

1. [x] **Q1 minimum-version CI leg.** Resolved by Architect ruling 3 (D13): O2. CI stays on 17.11, P7 owns the floor matrix, no `postgres:13` leg in P3. Probe F1–F7 recorded as evidence.

## Links

- ADRs: `pernix-architecture/adr/0001-transactional-row-writer-pattern.md` (point 3 clarification, D11), `docs/adr/0001-repository-layout-and-release-unit.md`
- Related specs: `docs/specs/2026-12-08-core-package/`
- Pattern reference: `pernix-outbox-relay/client/src/Pernix.OutboxRelay.Client.PostgreSql`, `pernix-outbox-relay/client/src/Pernix.OutboxRelay.Client/OutboxTable.cs`, `pernix-outbox-relay/client/tests/Pernix.OutboxRelay.Client.Docs.Unit.Tests/Snippets/SchemaSnippets.cs`
- Direction: `pernix-architecture/blocks/audit-trail.md` points 1, 2, 3, 6, 7, 9
