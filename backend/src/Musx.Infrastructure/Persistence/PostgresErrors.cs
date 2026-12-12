using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Musx.Infrastructure.Persistence;

public static class PostgresErrors
{
    public static bool IsUniqueViolation(DbUpdateException exception, string constraint) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } error
        && error.ConstraintName == constraint;
}
