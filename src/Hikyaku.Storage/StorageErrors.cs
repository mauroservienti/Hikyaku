using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hikyaku.Storage;

/// <summary>Recognizes database errors callers handle, on either engine.</summary>
public static class StorageErrors
{
    // PostgreSQL: unique_violation. SQL Server: duplicate key in a unique index (2601) or constraint (2627).
    const string PostgreSqlUniqueViolation = "23505";
    const int SqlServerUniqueIndex = 2601;
    const int SqlServerUniqueConstraint = 2627;

    public static bool IsUniqueViolation(DbUpdateException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        return exception.InnerException switch
        {
            PostgresException postgres => postgres.SqlState == PostgreSqlUniqueViolation,
            SqlException sql => sql.Number is SqlServerUniqueIndex or SqlServerUniqueConstraint,
            _ => false,
        };
    }
}
