using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Setup;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Academic.Curriculum;

[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.View)]
public class LessonLogPeriodsAppService(AcademicSetupAccess identity, IRepository<Employee, Guid> employees,
    DailyTimetableReader timetable, IRepository<PeriodLessonLog, Guid> logs, IPeriodLessonLogWriter writer)
    : ApplicationService, ILessonLogPeriodsAppService
{
    public async Task<LessonLogPeriodsDto> GetMyPeriodsAsync(LessonLogPeriodsInput input)
    {
        var (tenantId, teacherId) = await RequireTeacherAsync();
        var periods = await ReadPeriodsAsync(input, tenantId, teacherId);
        if (periods.Length == 0)
            return new(input.Date, periods);

        var timetableIds = periods.Select(period => period.Key.TimetableId).Distinct().ToArray();
        var saved = await AsyncExecuter.ToListAsync((await logs.GetQueryableAsync())
            .Where(log => log.TenantId == tenantId && log.SchoolDate == input.Date &&
                Enumerable.Contains(timetableIds, log.TimetableId))
            .Select(log => new { log.TimetableId, log.SlotId, log.SubjectId, log.ScheduledTeacherKey }));
        var savedKeys = saved.Select(log => (log.TimetableId, log.SlotId, log.SubjectId, log.ScheduledTeacherKey)).ToHashSet();
        var nowUtc = Clock.Now.ToUniversalTime();
        return new(input.Date, periods.Select(period =>
        {
            var key = period.Key;
            var isLogged = savedKeys.Contains((key.TimetableId, key.SlotId, key.SubjectId, key.ScheduledTeacherId ?? Guid.Empty));
            return period with { IsLogged = isLogged, CanLog = !isLogged && period.End.UtcDateTime <= nowUtc };
        }).ToArray());
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.Add)]
    [UnitOfWork(true)]
    public virtual async Task<SavedLessonLogDto> SaveAsync(SaveLessonLogInput input)
    {
        var (tenantId, teacherId) = await RequireTeacherAsync();
        var key = input.PeriodKey ?? throw new BusinessException(PeriodLessonLogRules.PeriodChanged);
        var periods = await ReadPeriodsAsync(new LessonLogPeriodsInput
        {
            Date = key.Date,
            AcademicYearId = input.AcademicYearId,
            AcademicMediumId = input.AcademicMediumId
        }, tenantId, teacherId);
        var matches = periods.Where(period => period.Key == key).Take(2).ToArray();
        if (matches.Length != 1)
            throw new BusinessException(PeriodLessonLogRules.PeriodChanged);
        var period = matches[0];
        if (period.End.UtcDateTime > Clock.Now.ToUniversalTime())
            throw new BusinessException(PeriodLessonLogRules.PeriodNotEnded);

        var scheduledTeacherKey = key.ScheduledTeacherId ?? Guid.Empty;
        if (await logs.AnyAsync(log => log.TenantId == tenantId && log.SchoolDate == key.Date &&
            log.TimetableId == key.TimetableId && log.SlotId == key.SlotId && log.SubjectId == key.SubjectId &&
            log.ScheduledTeacherKey == scheduledTeacherKey))
            throw new BusinessException(PeriodLessonLogRules.AlreadySaved);

        var entry = new PeriodLessonLog(GuidGenerator.Create(), tenantId, input.AcademicYearId,
            input.AcademicMediumId, period.StandardId, period.DivisionId, teacherId, key.Date, key.TimetableId,
            key.SlotId, key.SubjectId, key.ScheduledTeacherId, period.Start.UtcDateTime, period.End.UtcDateTime,
            period.IsSubstitution, input.ClassConducted, input.TopicCovered, input.MissedReason, input.Notes);
        await writer.InsertAsync(entry);
        return new(entry.Id, key, entry.ClassConducted, entry.TopicCovered, entry.MissedReason,
            entry.Notes, entry.CreationTime.ToUniversalTime());
    }

    private async Task<(Guid TenantId, Guid TeacherId)> RequireTeacherAsync()
    {
        var tenantId = await identity.RequireIdentityAsync();
        var userId = CurrentUser.Id;
        var teacherLinks = await AsyncExecuter.ToListAsync((await employees.GetQueryableAsync())
            .Where(employee => employee.TenantId == tenantId && employee.UserId == userId)
            .Select(employee => new { employee.Id, employee.EmployeeStatusType }).Take(2));
        if (teacherLinks.Count != 1 || teacherLinks[0].EmployeeStatusType != EmployeeStatusType.Active)
            throw new AbpAuthorizationException("Your account must be linked to exactly one active staff record to view lesson periods.");
        return (tenantId, teacherLinks[0].Id);
    }

    private async Task<LessonLogPeriodDto[]> ReadPeriodsAsync(LessonLogPeriodsInput input, Guid tenantId, Guid teacherId)
    {
        var rows = await timetable.ReadResponsibleTeacherAsync(new DailyTimetableInput
        {
            Date = input.Date,
            AcademicYearId = input.AcademicYearId,
            AcademicMediumId = input.AcademicMediumId
        }, tenantId, teacherId);

        return (from row in rows
                       where row.TimetableId.HasValue
                       from period in row.Periods
                       where period.SubjectId.HasValue
                       let key = new LessonLogPeriodKey(input.Date, row.TimetableId!.Value,
                           period.SlotId, period.SubjectId!.Value, period.OriginalTeacherId)
                       orderby period.Start, period.End, row.DivisionId, period.SlotId, period.SubjectId
                       select new LessonLogPeriodDto(key, row.StandardId, row.StandardName, row.DivisionId,
                           row.DivisionName, period.SubjectName, period.PeriodNumber, period.Start,
                           period.End, period.CoverageStatus == "substituted")).ToArray();
    }
}
