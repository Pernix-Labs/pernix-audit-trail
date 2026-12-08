using System.Data;
using System.Data.Common;
using System.Transactions;
using Npgsql;
using NpgsqlTypes;

namespace Pernix.AuditTrail.PostgreSql;

/// <summary>
/// Writes audit rows to one PostgreSQL audit table with raw Npgsql commands, inside the caller's transaction. Builds its
/// SQL once at construction, keeps no state after that and is safe for concurrent use from many transactions.
/// </summary>
/// <remarks>
/// Write-order rule: append after the business writes of the same transaction. The insert stamps <c>created_at</c>
/// from the injected <see cref="TimeProvider"/>, once per call, and reads nothing back, so the connecting role needs
/// only <c>INSERT</c> on the table and <c>USAGE</c> on its sequence. The writer never calls <c>Prepare()</c>: the SQL
/// text is fixed, so Npgsql auto-prepare applies when the adopter enables it (<c>Max Auto Prepare</c>).
/// </remarks>
public sealed class PostgreSqlAuditTrailWriter : IAuditTrailWriter
{
    private readonly TimeProvider timeProvider;
    private readonly string insertSql;

    /// <summary>Creates a writer for <paramref name="table"/> and builds its INSERT statement.</summary>
    /// <param name="table">The audit table, created with <see cref="AuditTable.Parse"/>.</param>
    /// <param name="timeProvider">The clock that stamps <c>created_at</c>.</param>
    /// <exception cref="ArgumentException"><paramref name="table"/> is <c>default(AuditTable)</c>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="timeProvider"/> is null.</exception>
    public PostgreSqlAuditTrailWriter(AuditTable table, TimeProvider timeProvider)
    {
        var tableText = table.ToString();
        if (tableText.Length == 0)
        {
            throw new ArgumentException("Audit table is default(AuditTable). Create it with AuditTable.Parse.", nameof(table));
        }

        ArgumentNullException.ThrowIfNull(timeProvider);
        Table = table;
        this.timeProvider = timeProvider;

        insertSql =
            $"INSERT INTO {tableText} ({AuditColumns.SubjectType}, {AuditColumns.SubjectId}, {AuditColumns.Action}, {AuditColumns.ActorId}, " +
            $"{AuditColumns.ActorType}, {AuditColumns.OnBehalfOf}, {AuditColumns.Scope}, {AuditColumns.CorrelationId}, {AuditColumns.Source}, " +
            $"{AuditColumns.StateSchema}, {AuditColumns.Description}, {AuditColumns.Comment}, {AuditColumns.Before}, {AuditColumns.After}, " +
            $"{AuditColumns.CreatedAt}) VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15)";
    }

    /// <summary>Gets the audit table this writer inserts into.</summary>
    public AuditTable Table { get; }

    /// <inheritdoc/>
    /// <remarks>
    /// Write-order rule: call this after the business writes of the same transaction. The writer never commits, rolls
    /// back, disposes or enlists the transaction. Guards run before anything is
    /// sent: a guard failure leaves the transaction untouched.
    /// </remarks>
    /// <exception cref="AuditNulCharacterException">A text field or snapshot of <paramref name="entry"/> holds U+0000.</exception>
    /// <exception cref="AuditPartitionMissingException">No partition covers <c>created_at</c>. The transaction cannot commit.</exception>
    public async Task AppendAsync(DbTransaction transaction, AuditEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(entry);
        var npgsqlTransaction = AsNpgsqlTransaction(transaction);
        var connection = ConnectionOf(npgsqlTransaction);
        NulGuard.Check(entry, nameof(entry), -1);
        ct.ThrowIfCancellationRequested();
        var now = timeProvider.GetUtcNow().UtcDateTime;

        await using var command = new NpgsqlCommand(insertSql, connection, npgsqlTransaction);
        AddParameters(command.Parameters, entry, now);
        await ExecuteAsync(command, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Write-order rule: call this after the business writes of the same transaction. The writer never commits, rolls
    /// back, disposes or enlists the transaction. Rows go as one
    /// <see cref="NpgsqlBatch"/>, share one <c>created_at</c> and get ascending <c>id</c> in list order. Every entry is
    /// checked before anything is sent: one bad entry sends no row.
    /// </remarks>
    /// <exception cref="ArgumentException">An element of <paramref name="entries"/> is null.</exception>
    /// <exception cref="AuditNulCharacterException">A text field or snapshot of an entry holds U+0000.</exception>
    /// <exception cref="AuditPartitionMissingException">No partition covers <c>created_at</c>. The transaction cannot commit.</exception>
    public async Task AppendAsync(DbTransaction transaction, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(entries);
        var npgsqlTransaction = AsNpgsqlTransaction(transaction);
        var connection = ConnectionOf(npgsqlTransaction);
        if (entries.Count == 0)
        {
            return;
        }

        Validate(entries);
        ct.ThrowIfCancellationRequested();
        var now = timeProvider.GetUtcNow().UtcDateTime;

        await using var batch = new NpgsqlBatch(connection, npgsqlTransaction);
        AddCommands(batch, entries, now);
        await ExecuteAsync(batch, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Write-order rule: call this after the business writes of the same scope. The writer never opens or enlists the
    /// connection, and never completes the scope. Open <paramref name="connection"/> inside the ambient
    /// <see cref="TransactionScope"/> with <c>Enlist=true</c> (the Npgsql default). A connection opened outside the scope or
    /// with <c>Enlist=false</c> is not enlisted: the audit row commits on its own and is not rolled back with the business
    /// write. Guards run before anything is sent.
    /// </remarks>
    /// <exception cref="AuditNulCharacterException">A text field or snapshot of <paramref name="entry"/> holds U+0000.</exception>
    /// <exception cref="AuditPartitionMissingException">No partition covers <c>created_at</c>. The transaction cannot commit.</exception>
    public async Task AppendEnlistedAsync(DbConnection connection, AuditEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(entry);
        var npgsqlConnection = AsEnlistedConnection(connection);
        NulGuard.Check(entry, nameof(entry), -1);
        ct.ThrowIfCancellationRequested();
        var now = timeProvider.GetUtcNow().UtcDateTime;

        await using var command = new NpgsqlCommand(insertSql, npgsqlConnection);
        AddParameters(command.Parameters, entry, now);
        await ExecuteAsync(command, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Write-order rule: call this after the business writes of the same scope. The writer never opens or enlists the
    /// connection, and never completes the scope. Open <paramref name="connection"/> inside the ambient
    /// <see cref="TransactionScope"/> with <c>Enlist=true</c> (the Npgsql default). A connection opened outside the scope or
    /// with <c>Enlist=false</c> is not enlisted: the audit row commits on its own and is not rolled back with the business
    /// write. Rows go as one <see cref="NpgsqlBatch"/>, share one <c>created_at</c> and get ascending <c>id</c> in
    /// list order. Every entry is checked before anything is sent: one bad entry sends no row.
    /// </remarks>
    /// <exception cref="ArgumentException">An element of <paramref name="entries"/> is null.</exception>
    /// <exception cref="AuditNulCharacterException">A text field or snapshot of an entry holds U+0000.</exception>
    /// <exception cref="AuditPartitionMissingException">No partition covers <c>created_at</c>. The transaction cannot commit.</exception>
    public async Task AppendEnlistedAsync(DbConnection connection, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(entries);
        var npgsqlConnection = AsEnlistedConnection(connection);
        if (entries.Count == 0)
        {
            return;
        }

        Validate(entries);
        ct.ThrowIfCancellationRequested();
        var now = timeProvider.GetUtcNow().UtcDateTime;

        await using var batch = new NpgsqlBatch(npgsqlConnection);
        AddCommands(batch, entries, now);
        await ExecuteAsync(batch, ct).ConfigureAwait(false);
    }

    private static NpgsqlTransaction AsNpgsqlTransaction(DbTransaction transaction) =>
        transaction as NpgsqlTransaction
        ?? throw new InvalidOperationException(
            $"Transaction type '{transaction.GetType().FullName}' is not supported. PostgreSqlAuditTrailWriter requires an NpgsqlTransaction.");

    private static NpgsqlConnection ConnectionOf(NpgsqlTransaction transaction)
    {
        var connection = transaction.Connection ?? throw TransactionCompleted(null);

        // Npgsql keeps Connection after completion (8.x would autocommit). IsolationLevel throws once completed.
        try
        {
            _ = transaction.IsolationLevel;
        }
        catch (InvalidOperationException exception) when (exception is not ObjectDisposedException)
        {
            throw TransactionCompleted(exception);
        }

        return connection;
    }

    private static InvalidOperationException TransactionCompleted(Exception? inner) =>
        new("The transaction is completed. Append inside an open transaction.", inner);

    private static NpgsqlConnection AsEnlistedConnection(DbConnection connection)
    {
        var npgsqlConnection = connection as NpgsqlConnection
            ?? throw new InvalidOperationException(
                $"Connection type '{connection.GetType().FullName}' is not supported. PostgreSqlAuditTrailWriter requires an NpgsqlConnection.");

        if (Transaction.Current is null)
        {
            throw new InvalidOperationException(
                "No ambient TransactionScope. Pass the DbTransaction to AppendAsync(DbTransaction, ...) instead.");
        }

        if (npgsqlConnection.State != ConnectionState.Open)
        {
            throw new InvalidOperationException(
                $"The connection is {npgsqlConnection.State}. Open it inside the TransactionScope before appending.");
        }

        return npgsqlConnection;
    }

    private static void Validate(IReadOnlyList<AuditEntry> entries)
    {
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i] ?? throw new ArgumentException($"entries[{i}] is null.", nameof(entries));
            NulGuard.Check(entry, nameof(entries), i);
        }
    }

    private void AddCommands(NpgsqlBatch batch, IReadOnlyList<AuditEntry> entries, DateTime now)
    {
        var commands = batch.BatchCommands;
        for (var i = 0; i < entries.Count; i++)
        {
            var command = new NpgsqlBatchCommand(insertSql);
            AddParameters(command.Parameters, entries[i], now);
            commands.Add(command);
        }
    }

    private static void AddParameters(NpgsqlParameterCollection parameters, AuditEntry entry, DateTime now)
    {
        parameters.Add(Text(entry.Subject.Type));
        parameters.Add(Text(entry.Subject.Id));
        parameters.Add(Text(entry.Action));
        parameters.Add(Text(entry.Actor.Id));
        parameters.Add(Text(entry.Actor.Type));
        parameters.Add(Text(entry.Actor.OnBehalfOf));
        parameters.Add(Text(entry.Scope));
        parameters.Add(Text(entry.CorrelationId));
        parameters.Add(Text(entry.Source));
        parameters.Add(new NpgsqlParameter<int> { NpgsqlDbType = NpgsqlDbType.Integer, TypedValue = entry.StateSchema });
        parameters.Add(Text(entry.Description));
        parameters.Add(Text(entry.Comment));
        parameters.Add(Jsonb(entry.Before));
        parameters.Add(Jsonb(entry.After));
        parameters.Add(new NpgsqlParameter<DateTime> { NpgsqlDbType = NpgsqlDbType.TimestampTz, TypedValue = now });
    }

    private static NpgsqlParameter Text(string? value) => value is null
        ? new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = DBNull.Value }
        : new NpgsqlParameter<string> { NpgsqlDbType = NpgsqlDbType.Text, TypedValue = value };

    // ReadOnlyMemory<byte> is sent as jsonb from the snapshot's memory, without a copy or transcode (F1).
    private static NpgsqlParameter Jsonb(AuditSnapshot? snapshot) => snapshot is null
        ? new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = DBNull.Value }
        : new NpgsqlParameter<ReadOnlyMemory<byte>> { NpgsqlDbType = NpgsqlDbType.Jsonb, TypedValue = snapshot.Utf8Json };

    private async Task ExecuteAsync(NpgsqlCommand command, CancellationToken ct)
    {
        try
        {
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (IsMissingPartition(exception))
        {
            throw new AuditPartitionMissingException(Table, exception);
        }
    }

    private async Task ExecuteAsync(NpgsqlBatch batch, CancellationToken ct)
    {
        try
        {
            await batch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (IsMissingPartition(exception))
        {
            throw new AuditPartitionMissingException(Table, exception);
        }
    }

    // Shipped DDL has no CHECK constraint, and adopter CHECKs carry a name, so 23514 without one is the partition miss (F2).
    private bool IsMissingPartition(PostgresException exception) =>
        exception.SqlState == PostgresErrorCodes.CheckViolation
        && exception.ConstraintName is null
        && string.Equals(exception.TableName, Table.Name, StringComparison.OrdinalIgnoreCase);
}
