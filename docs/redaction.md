# Redaction of personal data

Audit rows are append-only. `<prefix>_redact` is the one sanctioned change to existing rows: it replaces personal values in `before` and `after` of every row of one subject with markers, optionally clears `description` and `comment`, and records the call in a new row. It runs in the caller's transaction.

`<prefix>` is the `namePrefix` given to `AuditTrailSchema.Scripts`, by default the table name. The function lives in the table's schema. Examples on this page use table `audit.audit_trail` and the default prefix, so the function is `audit.audit_trail_redact`.

## Scripts and order

Redaction ships in mandatory script `V003` of `AuditTrailSchema.Scripts` and, for tables with immutability triggers, in immutability script `V002` of `AuditTrailSchema.ImmutabilityScripts`. Apply them in this order:

| Step | Script | Notes |
|---|---|---|
| 1 | `AuditTrailSchema.Scripts(table, namePrefix)`, `V001` to `V003` | `V003` creates `<prefix>_redact` (`SECURITY DEFINER`, `EXECUTE` revoked from `PUBLIC`) and the insert trigger `<prefix>_reserve_record`. |
| 2 | `AuditTrailSchema.ImmutabilityScripts(table, namePrefix)`, `V001` then `V002` | Optional. `V002` replaces `<prefix>_reject_change()` in place so it admits the UPDATE made inside `<prefix>_redact`. Applied before mandatory `V003` or before immutability `V001`, it fails with SQLSTATE `55000`. |
| 3 | `AuditTrailSchema.PrivilegesScript(table, appRole, namePrefix)` | App role gets INSERT and SELECT only. |
| 4 | `AuditTrailSchema.RedactionPrivilegesScript(table, appRole, definerRole, callerRole, namePrefix)` | After mandatory `V003`, after immutability `V002` when installed, after the privileges script. Unversioned and re-runnable. |

With immutability `V001` installed and `V002` missing, `<prefix>_redact` fails with SQLSTATE `23001` and changes nothing.

<!-- snippet: redaction-scripts -->
```csharp
var table = AuditTable.Parse("audit.audit_trail");

IReadOnlyList<AuditSchemaScript> mandatory = AuditTrailSchema.Scripts(table);
IReadOnlyList<AuditSchemaScript> immutability = AuditTrailSchema.ImmutabilityScripts(table);
string appGrants = AuditTrailSchema.PrivilegesScript(table, "audit_app");
string redactionGrants = AuditTrailSchema.RedactionPrivilegesScript(
    table, appRole: "audit_app", definerRole: "audit_redaction_owner", callerRole: "audit_redaction_tool");
```

Each `AuditSchemaScript` carries `Version`, `Name` and `Sql`. The package returns text only. The adopter's migration tool applies it.

## Roles

Three distinct roles. All must exist before the redaction privileges script runs.

| Role | Login | Privileges after the scripts |
|---|---|---|
| App role (`appRole`) | Yes | `SELECT` and `INSERT` on the table, `USAGE` on the `id` sequence. No `EXECUTE` on `<prefix>_redact`. |
| Definer role (`definerRole`) | `NOLOGIN` | Owns `<prefix>_redact`. `SELECT`, `INSERT` and `UPDATE (before, after, description, comment)` on the table, `USAGE` on the `id` sequence, `USAGE` on the table's schema. Nothing else. |
| Caller role (`callerRole`) | Yes | `EXECUTE` on `<prefix>_redact` and `USAGE` on the table's schema. No table privilege, so its direct UPDATE, DELETE and TRUNCATE fail with SQLSTATE `42501`. |

`RedactionPrivilegesScript` makes the definer role the owner of the function, revokes `EXECUTE` from `PUBLIC` and the app role, grants `EXECUTE` to the caller role, and revokes all table privileges from definer and caller before granting the ones above.

The script is one `DO` block and grants nothing when a check fails:

| Condition | SQLSTATE |
|---|---|
| App role is a member of the definer or caller role | `0LP01` |
| Definer or caller role is a member of the app role | `0LP01` |
| Caller role is a member of the definer role | `0LP01` |
| Definer role can log in | `0LP01` |
| App role owns `<prefix>_redact` | `0LP01` |
| `<prefix>_redact` is missing | `55000` |

The C# method throws `ArgumentException` before rendering when a role name is outside `[A-Za-z_][A-Za-z0-9_]*`, is a reserved keyword or `public`, or two roles are equal ignoring case.

Runner precondition: the role that applies the script must own `<prefix>_redact` and be able to `SET ROLE` to the definer role (a superuser, or a member of the definer role). Typical setup: the table owner is granted membership in the `NOLOGIN` definer role. The script grants the definer `CREATE` on the table's schema for the ownership transfer only and revokes it again.

Not tamper-evident: a superuser or a member of the definer role can bypass these rules.

## Calling `<prefix>_redact`

```sql
<prefix>_redact(
    subject_type   text,
    subject_id     text,
    paths          text[],
    clear_text     boolean,
    action         text,
    actor_id       text,
    created_at     timestamptz,
    actor_type     text DEFAULT NULL,
    on_behalf_of   text DEFAULT NULL,
    scope          text DEFAULT NULL,
    correlation_id text DEFAULT NULL,
    source         text DEFAULT NULL,
    comment        text DEFAULT NULL)
RETURNS integer
```

| Argument | Required | Meaning |
|---|---|---|
| `subject_type`, `subject_id` | Yes, non-empty | The subject. Every row whose type and id equal these byte-wise (`COLLATE "C"`) is redacted, regardless of `created_at`, except record rows. |
| `paths` | No | NULL counts as empty. May be empty when `clear_text` is `true`. A NULL element raises SQLSTATE `22023`. JSON Pointers into `before` and `after`. `""` is the whole snapshot, `~0` and `~1` escape `~` and `/`, a segment `*` matches every member or element at that level. A member literally named `*` cannot be targeted. |
| `clear_text` | Yes, not NULL | `true` also sets `description` and `comment` to NULL on the subject's rows. `false` leaves them. |
| `action` | Yes, non-empty | `action` of the record row. The library defines no action names. |
| `actor_id` | Yes, non-empty | `actor_id` of the record row. |
| `created_at` | Yes, not NULL | `created_at` of the record row. No default. Pass the application clock, as the writer does. Pass `now()` explicitly to use the database clock. |
| `actor_type`, `on_behalf_of`, `scope`, `correlation_id`, `source`, `comment` | No | Copied to the record row. |

It returns the number of the subject's rows in which `before`, `after`, `description` or `comment` changed. Record rows never count.

Argument errors raise SQLSTATE `22023` and change nothing: a required argument NULL or empty, a path that is NULL or not a JSON Pointer (the message names the path index, never a value), or `paths` NULL or empty with `clear_text` false.

The record row routes by its `created_at`. If no partition covers it, the call raises and changes nothing. See [Partitions](partitions.md).

<!-- snippet: redaction-call -->
```csharp
await using var transaction = await connection.BeginTransactionAsync(ct);
await using var command = new NpgsqlCommand(
    "SELECT audit.audit_trail_redact(@subject_type, @subject_id, @paths, @clear_text, @action, @actor_id, @created_at)",
    connection,
    transaction);
command.Parameters.AddWithValue("subject_type", "customer");
command.Parameters.AddWithValue("subject_id", "c-1042");
command.Parameters.AddWithValue("paths", new[] { "/email", "/addresses/*/street" });
command.Parameters.AddWithValue("clear_text", true);
command.Parameters.AddWithValue("action", "erased");
command.Parameters.AddWithValue("actor_id", "privacy-desk");
command.Parameters.AddWithValue("created_at", timeProvider.GetUtcNow());
var rows = (int)(await command.ExecuteScalarAsync(ct))!;
await transaction.CommitAsync(ct);
```

The connection runs as the caller role.

## Markers

Each matched value that is present and not JSON `null` becomes the JSON string `"$redacted:<n>"`. `<n>` is an integer from 1, numbered per path as given (wildcards included) over the subject's rows in `(created_at, id)` order, `before` before `after` within a row. The first distinct value gets 1, the next 2. Equal values share `<n>` under `jsonb` equality, so `1` and `1.0` are equal.

| Input | Result |
|---|---|
| Absent target | Unchanged. No member or element is added. |
| JSON `null` | Stays `null`. |
| SQL NULL snapshot | Stays NULL. |
| Scalar | `"$redacted:<n>"` |
| Object or array | `"$redacted:<n>"`. Changes inside it collapse into one change at its path, because its inner structure is itself personal data. |
| Path `""` | The whole snapshot becomes one marker string. |

Because equal values share a marker, the field-level diff of each row keeps its changed paths. The exception is a redacted object or array, whose inner changes become one change at its path: `Changed` when both sides got different `<n>`, `Added` or `Removed` when one side is absent, none when `<n>` is equal.

For arrays diffed by key, use `*` and never target the key member.

`<n>` is assigned over the rows present at the call. A later call on the same subject does not unify rows added since with markers already written, so an equal value in a later row can get a new `<n>`. A second identical call changes no row and returns 0.

Caveats:

- Equality of redacted values under one path stays visible within one subject. Two rows with the same `"$redacted:1"` held the same value.
- A literal string `"$redacted:<n>"` in data is indistinguishable from a marker. The writer accepts it.

## Reading redacted rows

A redacted member, or a whole snapshot redacted with `""`, becomes a JSON string. Deserializing a redacted row into the original typed snapshot fails when a marker lands in a non-string member: `System.Text.Json` throws `JsonException`.

Read redacted history in one of these ways:

- Raw JSON from `AuditRecord.Before` and `AuditRecord.After` (UTF-8 bytes), for example with `JsonDocument.Parse`.
- The diff, through `AuditRecord.Changes()`.
- Typed reads into tolerant types whose personal members are strings, or that accept a string in place of an object or number.

<!-- snippet: redaction-read-raw -->
```csharp
foreach (var record in page.Records)
{
    if (record.After is { } after)
    {
        using var document = JsonDocument.Parse(after);
        // A redacted member reads as JsonValueKind.String with a "$redacted:" value.
    }
}
```

## Erasing a person

One call covers one subject. To erase a person, find every subject that holds their data through `IAuditTrailReader` and call `<prefix>_redact` once per subject. The reads need `SELECT`, which the caller role lacks, so run them on an app-role connection. Run the redact calls on a caller-role connection. The redact calls may share one transaction on that connection, so they commit or roll back together. The reads are not part of it.

<!-- snippet: redaction-erase-person -->
```csharp
var reader = new PostgreSqlAuditTrailReader(AuditTable.Parse("audit.audit_trail"));
var window = new AuditTimeWindow(retentionStart, retentionEnd);
var subjects = new HashSet<AuditSubject>();
string? cursor = null;
do
{
    var page = await reader.BySubjectIdPrefixAsync(
        appConnection, null, "customer", "c-1042", '/', window, AuditReadDirection.OldestFirst, 1000, cursor, ct);
    foreach (var record in page.Records)
    {
        subjects.Add(record.Subject);
    }

    cursor = page.NextCursor;
}
while (cursor is not null);

await using var transaction = await callerConnection.BeginTransactionAsync(ct);
foreach (var subject in subjects)
{
    // One audit.audit_trail_redact call per subject on callerConnection, in this transaction.
}

await transaction.CommitAsync(ct);
```

Which reads find a person's subjects depends on how the adopter keys subjects. `BySubjectAsync`, `BySubjectTypeAsync`, `BySubjectIdPrefixAsync` and `ByScopesAsync` are available. The window must stay fixed across the pages of one read.

## Record rows

Each call inserts one record row in the same transaction:

| Column | Value |
|---|---|
| `subject_type`, `subject_id` | The redacted subject |
| `action`, `actor_id`, `created_at` | Required arguments |
| `actor_type`, `on_behalf_of`, `scope`, `correlation_id`, `source`, `comment` | Optional arguments, default NULL |
| `description` | NULL |
| `state_schema` | 1 |
| `before` | SQL NULL |
| `after` | `{"$redaction": {"paths": [...], "clear_text": <bool>, "rows": <n>}}` |

The shape `before` SQL NULL with `after` a JSON object holding a top-level `"$redaction"` member is reserved:

- Only `<prefix>_redact` inserts it. The `BEFORE INSERT` trigger `<prefix>_reserve_record` rejects any other insert of that shape with SQLSTATE `42501`. The writer rejects it before sending with `AuditReservedRecordException`.
- Record rows are never redacted or cleared, by this call or later calls. With immutability `V002` installed, any UPDATE of a record row is rejected with SQLSTATE `23001`.
- Record `paths` and `comment` are never redactable, so they must hold no personal data. Use `*` instead of a member name that is itself a personal value, for example a map keyed by email address.

A second identical call still inserts its own record row.

## Concurrency

Rows of the subject inserted by a transaction that commits after the redaction's snapshot are not redacted. Stop writing the personal data first, or call `<prefix>_redact` again after those writes commit.

`<prefix>_redact` locks the subject's rows (`FOR UPDATE`) before it computes markers. Under READ COMMITTED a concurrent redaction of the same subject waits and then sees the first one's result. Under REPEATABLE READ or SERIALIZABLE the second call fails with SQLSTATE `40001` and the caller retries.

## What is never redacted

Only `before`, `after`, `description` and `comment` change. `subject_type`, `subject_id`, `actor_id`, `actor_type`, `on_behalf_of`, `scope`, `correlation_id`, `source`, `action`, `state_schema`, `created_at` and `id` stay as written. `subject_id`, `actor_id` and `on_behalf_of` must be opaque identifiers, never personal data such as names or email addresses.
