using System.Data;
using System.Data.Common;
using Npgsql;
using NpgsqlTypes;

namespace Pernix.AuditTrail.PostgreSql;

/// <summary>
/// Reads audit rows from one PostgreSQL audit table in keyset pages with raw Npgsql commands, on the caller's open
/// connection. Builds every SELECT text once at construction, keeps no state after that and is safe for concurrent use.
/// </summary>
/// <remarks>
/// <para>
/// Rows are ordered by <c>created_at</c>, stamped from the writer's application clock at write, then by <c>id</c>. This
/// is not commit order. A transaction that commits after a page is read may hold rows whose <c>(created_at, id)</c>
/// lies before the cursor, and paging forward does not return them.
/// </para>
/// <para>
/// Each read runs one command, served by one index per partition. PostgreSQL stores <c>created_at</c> with microsecond
/// precision, so window bounds are compared at microsecond precision. A cursor is bound to this reader's table, read,
/// filters, window and direction. The table is compared as written, so a cursor issued for <c>audit</c> is rejected
/// with <see cref="AuditInvalidCursorException"/> by a reader for <c>public.audit</c>. A bad or foreign cursor throws <see cref="AuditInvalidCursorException"/> before any
/// SQL runs. The reader performs no authorization and never calls <c>Prepare()</c>: the SQL texts are fixed, so Npgsql
/// auto-prepare applies when the adopter enables it.
/// </para>
/// </remarks>
public sealed class PostgreSqlAuditTrailReader : IAuditTrailReader
{
    private const int MinPageSize = 1;
    private const int MaxPageSize = 1000;

    private const int IdOrdinal = 0;
    private const int CreatedAtOrdinal = 1;
    private const int SubjectTypeOrdinal = 2;
    private const int SubjectIdOrdinal = 3;
    private const int ActionOrdinal = 4;
    private const int ActorIdOrdinal = 5;
    private const int ActorTypeOrdinal = 6;
    private const int OnBehalfOfOrdinal = 7;
    private const int ScopeOrdinal = 8;
    private const int CorrelationIdOrdinal = 9;
    private const int SourceOrdinal = 10;
    private const int StateSchemaOrdinal = 11;
    private const int DescriptionOrdinal = 12;
    private const int CommentOrdinal = 13;
    private const int BeforeOrdinal = 14;
    private const int AfterOrdinal = 15;

    private static readonly ReadOnlyMemory<byte>? AbsentJson = null;

    private readonly string[] texts;

    /// <summary>Creates a reader for <paramref name="table"/> and builds its SELECT statements.</summary>
    /// <param name="table">The audit table, created with <see cref="AuditTable.Parse"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="table"/> is <c>default(AuditTable)</c>.</exception>
    public PostgreSqlAuditTrailReader(AuditTable table)
    {
        var tableText = table.ToString();
        if (tableText.Length == 0)
        {
            throw new ArgumentException("Audit table is default(AuditTable). Create it with AuditTable.Parse.", nameof(table));
        }

        Table = table;
        texts = ReaderSql.Build(tableText);
    }

    /// <summary>Gets the audit table this reader selects from.</summary>
    public AuditTable Table { get; }

    /// <inheritdoc/>
    /// <remarks>
    /// Served by the <c>subject_type, subject_id, created_at, id</c> index with no sort. Type and id compare byte-wise.
    /// Window bounds keep microsecond precision. The cursor is bound to this table, the subject, the window and the
    /// direction. No authorization is performed.
    /// </remarks>
    /// <exception cref="AuditInvalidCursorException">
    /// <paramref name="cursor"/> is malformed, has an unknown version, fails its integrity check or was issued for
    /// another read, table, filter, window or direction.
    /// </exception>
    public async Task<AuditPage> BySubjectAsync(
        DbConnection connection,
        DbTransaction? transaction,
        AuditSubject subject,
        AuditTimeWindow window,
        AuditReadDirection direction,
        int pageSize,
        string? cursor,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var (npgsqlConnection, npgsqlTransaction) = Guard(connection, transaction);
        FilterText.Subject(subject);
        CheckPaging(window, direction, pageSize);
        var hash = AuditCursor.QueryHash(Table.ToString(), subject, window);
        var keyset = Keyset(cursor, ReadKind.Subject, direction, hash);
        ct.ThrowIfCancellationRequested();

        await using var command = Command(ReaderSql.Shape.Subject, direction, keyset, npgsqlConnection, npgsqlTransaction);
        var parameters = command.Parameters;
        parameters.Add(Text(subject.Type));
        parameters.Add(Text(subject.Id));
        AddPaging(parameters, window, keyset, pageSize);
        return await ExecuteAsync(command, ReadKind.Subject, direction, pageSize, hash, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Served by the <c>subject_type, created_at, id</c> index with no sort. The type compares byte-wise. Window bounds
    /// keep microsecond precision. The cursor is bound to this table, the type, the window and the direction. No
    /// authorization is performed.
    /// </remarks>
    /// <exception cref="AuditInvalidCursorException">
    /// <paramref name="cursor"/> is malformed, has an unknown version, fails its integrity check or was issued for
    /// another read, table, filter, window or direction.
    /// </exception>
    public async Task<AuditPage> BySubjectTypeAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string subjectType,
        AuditTimeWindow window,
        AuditReadDirection direction,
        int pageSize,
        string? cursor,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(subjectType);
        var (npgsqlConnection, npgsqlTransaction) = Guard(connection, transaction);
        FilterText.Require(subjectType, nameof(subjectType));
        CheckPaging(window, direction, pageSize);
        var hash = AuditCursor.QueryHash(Table.ToString(), subjectType, window);
        var keyset = Keyset(cursor, ReadKind.SubjectType, direction, hash);
        ct.ThrowIfCancellationRequested();

        await using var command = Command(ReaderSql.Shape.SubjectType, direction, keyset, npgsqlConnection, npgsqlTransaction);
        var parameters = command.Parameters;
        parameters.Add(Text(subjectType));
        AddPaging(parameters, window, keyset, pageSize);
        return await ExecuteAsync(command, ReadKind.SubjectType, direction, pageSize, hash, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Served by the <c>subject_type, subject_id, created_at, id</c> index with an equality branch and a
    /// <c>COLLATE "C"</c> range branch, so every character of the prefix matches literally and byte-wise. A prefix read
    /// sorts every match in the window (top-N sort) before it returns a page. A narrow window keeps it cheap because
    /// partition pruning applies. Window bounds keep microsecond precision. The cursor is bound to this table, the
    /// type, prefix, separator, window and direction. No authorization is performed.
    /// </remarks>
    /// <exception cref="AuditInvalidCursorException">
    /// <paramref name="cursor"/> is malformed, has an unknown version, fails its integrity check or was issued for
    /// another read, table, filter, window or direction.
    /// </exception>
    public async Task<AuditPage> BySubjectIdPrefixAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string subjectType,
        string subjectIdPrefix,
        char separator,
        AuditTimeWindow window,
        AuditReadDirection direction,
        int pageSize,
        string? cursor,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(subjectType);
        ArgumentNullException.ThrowIfNull(subjectIdPrefix);
        var (npgsqlConnection, npgsqlTransaction) = Guard(connection, transaction);
        FilterText.Require(subjectType, nameof(subjectType));
        FilterText.Separator(separator);
        FilterText.Prefix(subjectIdPrefix, separator);
        CheckPaging(window, direction, pageSize);
        var hash = AuditCursor.QueryHash(Table.ToString(), subjectType, subjectIdPrefix, separator, window);
        var keyset = Keyset(cursor, ReadKind.SubjectIdPrefix, direction, hash);
        ct.ThrowIfCancellationRequested();

        var (lower, upper) = SubjectIdRange.For(subjectIdPrefix, separator);
        await using var command = Command(ReaderSql.Shape.Prefix, direction, keyset, npgsqlConnection, npgsqlTransaction);
        var parameters = command.Parameters;
        parameters.Add(Text(subjectType));
        parameters.Add(Text(subjectIdPrefix));
        parameters.Add(Text(lower));
        parameters.Add(Text(upper));
        AddPaging(parameters, window, keyset, pageSize);
        return await ExecuteAsync(command, ReadKind.SubjectIdPrefix, direction, pageSize, hash, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The scope set is sent as one <c>text[]</c> parameter. Each scope reads at most page size + 1 rows from the
    /// <c>scope, created_at, id</c> index, then one sort merges them. Scopes compare byte-wise. Duplicate scopes are
    /// ignored and element order does not change the result or the cursor. When <paramref name="includeUnscoped"/> is
    /// true, the NULL-scope branch may be served by a primary-key scan filtered on <c>scope IS NULL</c>, whose cost
    /// grows with the window. A narrow window keeps it cheap. Window bounds keep microsecond precision. The cursor is
    /// bound to this table, the scope set, <paramref name="includeUnscoped"/>, the window and the direction. No
    /// authorization is performed.
    /// </remarks>
    /// <exception cref="AuditInvalidCursorException">
    /// <paramref name="cursor"/> is malformed, has an unknown version, fails its integrity check or was issued for
    /// another read, table, filter, window or direction.
    /// </exception>
    public async Task<AuditPage> ByScopesAsync(
        DbConnection connection,
        DbTransaction? transaction,
        IReadOnlyList<string> scopes,
        bool includeUnscoped,
        AuditTimeWindow window,
        AuditReadDirection direction,
        int pageSize,
        string? cursor,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(scopes);
        var (npgsqlConnection, npgsqlTransaction) = Guard(connection, transaction);
        var sortedScopes = FilterText.Scopes(scopes);
        CheckPaging(window, direction, pageSize);
        var hash = AuditCursor.QueryHash(Table.ToString(), sortedScopes, includeUnscoped, window);
        var keyset = Keyset(cursor, ReadKind.Scopes, direction, hash);
        ct.ThrowIfCancellationRequested();

        var shape = includeUnscoped ? ReaderSql.Shape.ScopesUnscoped : ReaderSql.Shape.Scopes;
        await using var command = Command(shape, direction, keyset, npgsqlConnection, npgsqlTransaction);
        var parameters = command.Parameters;
        parameters.Add(new NpgsqlParameter<string[]> { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, TypedValue = sortedScopes });
        AddPaging(parameters, window, keyset, pageSize);
        return await ExecuteAsync(command, ReadKind.Scopes, direction, pageSize, hash, ct).ConfigureAwait(false);
    }

    private static (NpgsqlConnection Connection, NpgsqlTransaction? Transaction) Guard(
        DbConnection connection, DbTransaction? transaction)
    {
        var npgsqlConnection = NpgsqlGuards.AsNpgsqlConnection(connection, nameof(PostgreSqlAuditTrailReader));
        NpgsqlGuards.RequireOpenForRead(npgsqlConnection);
        if (transaction is null)
        {
            return (npgsqlConnection, null);
        }

        var npgsqlTransaction = NpgsqlGuards.AsNpgsqlTransaction(transaction, nameof(PostgreSqlAuditTrailReader));
        var transactionConnection = NpgsqlGuards.ConnectionOf(npgsqlTransaction, "Read");
        NpgsqlGuards.RequireSameConnection(npgsqlConnection, transactionConnection);
        return (npgsqlConnection, npgsqlTransaction);
    }

    private static void CheckPaging(AuditTimeWindow window, AuditReadDirection direction, int pageSize)
    {
        if (window.From >= window.To)
        {
            throw new ArgumentException("The window is default(AuditTimeWindow). Create it with a start before its end.", nameof(window));
        }

        if (direction is not (AuditReadDirection.NewestFirst or AuditReadDirection.OldestFirst))
        {
            throw new ArgumentOutOfRangeException(nameof(direction), direction, "Direction is not a defined AuditReadDirection member.");
        }

        if (pageSize is < MinPageSize or > MaxPageSize)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), pageSize, $"Page size must be {MinPageSize} to {MaxPageSize}.");
        }
    }

    private static (DateTime CreatedAtUtc, long Id)? Keyset(
        string? cursor, ReadKind kind, AuditReadDirection direction, ulong hash) =>
        cursor is null ? null : AuditCursor.Decode(cursor, kind, direction, hash);

    private NpgsqlCommand Command(
        ReaderSql.Shape shape,
        AuditReadDirection direction,
        (DateTime CreatedAtUtc, long Id)? keyset,
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction)
    {
        var page = keyset is null ? ReaderSql.Page.First : ReaderSql.Page.Next;
        return new NpgsqlCommand(texts[ReaderSql.Index(shape, direction, page)], connection, transaction);
    }

    private static void AddPaging(
        NpgsqlParameterCollection parameters, AuditTimeWindow window, (DateTime CreatedAtUtc, long Id)? keyset, int pageSize)
    {
        parameters.Add(Timestamp(window.From.UtcDateTime));
        parameters.Add(Timestamp(window.To.UtcDateTime));
        if (keyset is { } position)
        {
            parameters.Add(Timestamp(position.CreatedAtUtc));
            parameters.Add(new NpgsqlParameter<long> { NpgsqlDbType = NpgsqlDbType.Bigint, TypedValue = position.Id });
        }

        parameters.Add(new NpgsqlParameter<int> { NpgsqlDbType = NpgsqlDbType.Integer, TypedValue = pageSize + 1 });
    }

    private static NpgsqlParameter<string> Text(string value) =>
        new() { NpgsqlDbType = NpgsqlDbType.Text, TypedValue = value };

    private static NpgsqlParameter<DateTime> Timestamp(DateTime utc) =>
        new() { NpgsqlDbType = NpgsqlDbType.TimestampTz, TypedValue = utc };

    private static async Task<AuditPage> ExecuteAsync(
        NpgsqlCommand command, ReadKind kind, AuditReadDirection direction, int pageSize, ulong hash, CancellationToken ct)
    {
        var records = new List<AuditRecord>();
        var lastCreatedAt = default(DateTime);
        var lastId = 0L;
        string? nextCursor = null;

        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (records.Count == pageSize)
            {
                nextCursor = AuditCursor.Encode(kind, direction, lastCreatedAt, lastId, hash);
                break;
            }

            lastId = reader.GetInt64(IdOrdinal);
            lastCreatedAt = reader.GetFieldValue<DateTime>(CreatedAtOrdinal);
            records.Add(Map(reader, lastId, lastCreatedAt));
        }

        return new AuditPage(records, nextCursor);
    }

    private static AuditRecord Map(NpgsqlDataReader reader, long id, DateTime createdAtUtc)
    {
        var subjectType = reader.GetString(SubjectTypeOrdinal);
        var subjectId = reader.GetString(SubjectIdOrdinal);
        var action = reader.GetString(ActionOrdinal);
        var actorId = reader.GetString(ActorIdOrdinal);
        var actorType = NullableText(reader, ActorTypeOrdinal);
        var onBehalfOf = NullableText(reader, OnBehalfOfOrdinal);
        var scope = NullableText(reader, ScopeOrdinal);
        var correlationId = NullableText(reader, CorrelationIdOrdinal);
        var source = NullableText(reader, SourceOrdinal);
        var stateSchema = reader.GetInt32(StateSchemaOrdinal);
        var description = NullableText(reader, DescriptionOrdinal);
        var comment = NullableText(reader, CommentOrdinal);
        var before = Json(reader, BeforeOrdinal);
        var after = Json(reader, AfterOrdinal);

        return new AuditRecord(
            id,
            new DateTimeOffset(createdAtUtc),
            new AuditSubject(subjectType, subjectId),
            action,
            new AuditActor(actorId, actorType, onBehalfOf),
            stateSchema,
            scope,
            correlationId,
            source,
            description,
            comment,
            before,
            after);
    }

    private static string? NullableText(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static ReadOnlyMemory<byte>? Json(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? AbsentJson : reader.GetFieldValue<byte[]>(ordinal);
}
