using System.Data;
using System.Data.Common;
using Npgsql;

namespace Pernix.AuditTrail.PostgreSql;

internal static class NpgsqlGuards
{
    public static NpgsqlTransaction AsNpgsqlTransaction(DbTransaction transaction, string component) =>
        transaction as NpgsqlTransaction
        ?? throw new InvalidOperationException(
            $"Transaction type '{transaction.GetType().FullName}' is not supported. {component} requires an NpgsqlTransaction.");

    public static NpgsqlConnection ConnectionOf(NpgsqlTransaction transaction, string action)
    {
        var connection = transaction.Connection ?? throw TransactionCompleted(action, null);

        // Npgsql keeps Connection after completion (8.x would autocommit). IsolationLevel throws once completed.
        try
        {
            _ = transaction.IsolationLevel;
        }
        catch (InvalidOperationException exception) when (exception is not ObjectDisposedException)
        {
            throw TransactionCompleted(action, exception);
        }

        return connection;
    }

    public static NpgsqlConnection AsNpgsqlConnection(DbConnection connection, string component) =>
        connection as NpgsqlConnection
        ?? throw new InvalidOperationException(
            $"Connection type '{connection.GetType().FullName}' is not supported. {component} requires an NpgsqlConnection.");

    public static void RequireOpenForRead(NpgsqlConnection connection)
    {
        if (connection.State != ConnectionState.Open)
        {
            throw new InvalidOperationException($"The connection is {connection.State}. Open it before reading.");
        }
    }

    public static void RequireSameConnection(NpgsqlConnection connection, NpgsqlConnection transactionConnection)
    {
        if (!ReferenceEquals(connection, transactionConnection))
        {
            throw new InvalidOperationException("The transaction belongs to another connection.");
        }
    }

    private static InvalidOperationException TransactionCompleted(string action, Exception? inner) =>
        new($"The transaction is completed. {action} inside an open transaction.", inner);
}
