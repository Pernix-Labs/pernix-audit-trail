using System.Data.Common;

namespace Pernix.AuditTrail.EntityFrameworkCore;

internal static class DbTransactionState
{
    public static bool IsCompleted(DbTransaction transaction)
    {
        try
        {
            return transaction.Connection is null;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }
}
