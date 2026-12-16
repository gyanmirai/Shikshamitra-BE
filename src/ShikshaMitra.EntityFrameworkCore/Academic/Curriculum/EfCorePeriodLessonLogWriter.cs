using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ShikshaMitra.Academic.Curriculum;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.EntityFrameworkCore.Academic.Curriculum;

public class EfCorePeriodLessonLogWriter(IDbContextProvider<ShikshaMitraDbContext> contexts)
    : IPeriodLessonLogWriter, ITransientDependency
{
    public async Task InsertAsync(PeriodLessonLog log)
    {
        var db = await contexts.GetDbContextAsync();
        db.PeriodLessonLogs.Add(log);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException error) when (IsPeriodConflict(error.InnerException))
        {
            db.Entry(log).State = EntityState.Detached;
            throw new BusinessException(PeriodLessonLogRules.AlreadySaved, innerException: error);
        }
    }

    private static bool IsPeriodConflict(Exception? error) =>
        error is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: PeriodLessonLogConfiguration.PeriodIndex } ||
        error?.GetType().Name == "SqliteException" &&
        (int?)error.GetType().GetProperty("SqliteExtendedErrorCode")?.GetValue(error) == 2067 &&
        error.Message.Contains($"{PeriodLessonLogConfiguration.TableName}.ScheduledTeacherKey", StringComparison.Ordinal);
}
