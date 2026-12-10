# Reads

`IAuditTrailReader` reads audit rows in keyset pages on the caller's open connection, in the caller's transaction when one is given. Every read is bounded by a time window, a page size and a direction. `PostgreSqlAuditTrailReader` is the PostgreSQL implementation. It builds its SQL texts once at construction, keeps no state after that and is safe for concurrent use.

Examples on this page use table `audit.audit_trail`.

## Read kinds

| Method | Returns rows whose | Served by |
|---|---|---|
| `BySubjectAsync(connection, transaction, subject, window, direction, pageSize, cursor, ct)` | subject type and subject id equal `subject`. Byte-wise. | Index `subject_type, subject_id, created_at, id`, no sort |
| `BySubjectTypeAsync(connection, transaction, subjectType, window, direction, pageSize, cursor, ct)` | subject type equals `subjectType`. Byte-wise. | Index `subject_type, created_at, id`, no sort |
| `BySubjectIdPrefixAsync(connection, transaction, subjectType, subjectIdPrefix, separator, window, direction, pageSize, cursor, ct)` | subject type equals `subjectType` and subject id equals `subjectIdPrefix` or starts with `subjectIdPrefix` followed by `separator`. Byte-wise, every character literal. | Index `subject_type, subject_id, created_at, id`, then a top-N sort. See [Prefix read cost](#prefix-read-cost). |
| `ByScopesAsync(connection, transaction, scopes, includeUnscoped, window, direction, pageSize, cursor, ct)` | scope equals any element of `scopes`, plus rows with a NULL scope when `includeUnscoped` is true. Byte-wise. | Index `scope, created_at, id`, at most page size + 1 rows per scope, then one sort. See [Unscoped branch cost](#unscoped-branch-cost). |

Prefix `order-1` with separator `/` matches `order-1` and `order-1/5`, never `order-10`. `subjectIdPrefix` must not end with `separator`. `separator` must not be U+0000 or a surrogate.

`scopes` holds 1 to 100 elements, none null or empty. Duplicates are ignored, so each row appears once. Element order does not change the result or the cursor.

No method performs authorization. The caller decides which subjects, types and scopes it may read. The caller owns the connection and the transaction. No method opens, closes, begins, commits, rolls back or enlists anything. A database error raised by a read aborts the caller's transaction, as PostgreSQL does for any statement error.

## Registration

| Method | Registers |
|---|---|
| `AddPostgreSqlAuditTrailReader(services, table)` | One `PostgreSqlAuditTrailReader` for `table` as the singleton `IAuditTrailReader` |
| `AddKeyedPostgreSqlAuditTrailReader(services, key, table)` | The same, as the keyed singleton `IAuditTrailReader` under `key` |

Both parse `table` with `AuditTable.Parse` at registration and add no `TimeProvider`. Without DI, construct the reader directly:

<!-- snippet: reads-construct -->
```csharp
var reader = new PostgreSqlAuditTrailReader(AuditTable.Parse("audit.audit_trail"));
```

## Parameters

| Parameter | Rule |
|---|---|
| `window` | `AuditTimeWindow(from, to)`, half-open `[from, to)` on `created_at`. Bounds compare as UTC instants at microsecond precision. `default(AuditTimeWindow)` is rejected. |
| `direction` | `AuditReadDirection.NewestFirst` (`created_at` then `id` descending) or `AuditReadDirection.OldestFirst` (ascending). `default` is rejected. |
| `pageSize` | 1 to 1000 for `PostgreSqlAuditTrailReader`. |
| `cursor` | `null` for the first page, else the `NextCursor` of the previous page of the same read. Required: there is no default value. |

## Paging

Reads use keyset paging on `(created_at, id)`. There is no offset, no page number and no count. The reader fetches at most page size + 1 rows: when the extra row exists, `AuditPage.NextCursor` holds the cursor for the next page, else it is `null`. A last page with exactly page size rows returns a `null` cursor.

<!-- snippet: reads-paging -->
```csharp
var window = new AuditTimeWindow(
    new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero),
    new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
var subject = new AuditSubject("order", "order-1");

string? cursor = null;
do
{
    AuditPage page = await reader.BySubjectAsync(
        connection, transaction: null, subject, window, AuditReadDirection.NewestFirst, pageSize: 50, cursor, ct);

    foreach (AuditRecord record in page.Records)
    {
        IReadOnlyList<AuditChange> changes = record.Changes();
        // ...
    }

    cursor = page.NextCursor;
}
while (cursor is not null);
```

Keep the window fixed across the pages of one read. A sliding bound, such as `to = now` on each call, invalidates the cursor.

## Order

Rows are ordered by `created_at`, then by `id`. `created_at` is stamped from the writer's application clock at write. Rows of one write call share `created_at` and order by `id`.

This is not commit order. A transaction that commits after a page is read may hold rows whose `(created_at, id)` lies before the cursor. Paging forward does not return them.

## Cursor

The cursor is an opaque string. It is bound to this reader's table, the read kind, its filters, the window and the direction. For `ByScopesAsync` the scope set is bound as a sorted, distinct set, and `includeUnscoped` is bound too, so switching it invalidates the cursor.

The table is compared as written. A cursor issued by a reader for `audit` is rejected by a reader for `public.audit`, even when both name the same table. Use one table text for every reader that shares cursors.

A cursor that is malformed, has an unknown version, fails its integrity check or was issued for another read, table, filter, window or direction throws `AuditInvalidCursorException` before any SQL runs, so the caller's transaction stays usable.

| `AuditInvalidCursorException` | Value |
|---|---|
| Base type | `ArgumentException` |
| `ParamName` | `cursor` |
| `Message` | Fixed text per fault. Never contains the cursor text or decoded values. |
| Recovery | Restart paging from the first page with a `null` cursor. |

A cursor is not an access token. Its integrity check uses no secret and only detects accidental and casual edits. A caller that knows the format can mint a cursor, which only moves the position inside the filters and window it already passed.

## Prefix read cost

`BySubjectIdPrefixAsync` sorts every match in the window (top-N sort) before it returns a page. Its cost grows with the number of matching rows in the window, on every page. A narrow window keeps it cheap because partition pruning skips the months outside it.

[`BENCHMARKS.md`](../BENCHMARKS.md#reads), page size 50, 12-month window over 12 monthly partitions, prefix matching 1% of `order` rows:

| Dataset | Rows examined, first page | Rows examined, next page | First page time (μs) | Next page time (μs) |
|---:|---:|---:|---:|---:|
| 100k rows | 1,000 | 950 | 801.2 | 1,102.5 |
| 1M rows | 10,000 | 9,950 | 3,748.6 | 3,984.4 |

The plan is a Bitmap Heap Scan (BitmapOr on the subject index) in each of the 12 partitions, followed by a top-N heapsort. Ten times the matches means ten times the rows examined. A page allocates about 50 KB on the client at both sizes.

## Unscoped branch cost

With `includeUnscoped` true, `ByScopesAsync` adds a branch for NULL-scope rows. PostgreSQL may serve it with a primary-key scan on `(created_at, id)` filtered on `scope IS NULL`. That scan reads rows of every scope until it has page size + 1 unscoped rows, so its cost grows with the window and with how sparse unscoped rows are. A narrow window keeps it cheap.

[`BENCHMARKS.md`](../BENCHMARKS.md#unscoped-branch) measured this branch with 10% of rows unscoped, page size 50 and a 12-month window. It recorded no finding:

| Case | 100k rows (μs) | 1M rows (μs) | Rows removed by filter, `scope IS NULL` branch |
|---|---:|---:|---:|
| `UnscopedFirstPage` (`includeUnscoped: true`) | 885.9 | 728.0 | 378 at both sizes |
| `ScopedFirstPage` (`includeUnscoped: false`) | 471.0 | 474.5 | n/a |

Both cases stop in the newest partition at both sizes. The branch cost depends on how dense unscoped rows are near the window's newest end, not on table size. A dataset with few recent unscoped rows examines more. That case is not measured.
