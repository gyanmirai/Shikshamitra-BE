using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Common;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Academic.Timetable.Substitutions;

public partial class SubstitutionAppService
{
    private static List<string> BuildRiskAlerts(List<SubstitutionRequest> rows)
    {
        var alerts = new List<string>();
        var pending = rows.Count(x => x.Status == SubstitutionStatus.Pending);
        var conflicts = rows.Count(x => x.Status == SubstitutionStatus.Conflict);
        var waitingAck = rows.Count(x => x.Status == SubstitutionStatus.WaitingAck);
        if (pending > 0) alerts.Add($"{pending} substitution request(s) still need assignment.");
        if (waitingAck > 0) alerts.Add($"{waitingAck} duty assignment(s) are waiting for acknowledgement.");
        if (conflicts > 0) alerts.Add($"{conflicts} substitution request(s) have hard conflicts.");
        return alerts;
    }

    private async Task<List<SuggestedTeacherDto>> BuildWorkloadSnapshotAsync(DateTime date, Guid? academicMediumId)
    {
        var contextTeacherUserIds = await GetTeacherUserIdsForAcademicMediumAsync(academicMediumId);
        var employees = await employeeRepository.GetListAsync(x =>
            !x.EmployeeStatusType.HasValue || x.EmployeeStatusType == EmployeeStatusType.Active);
        HashSet<Guid>? visibleTeacherIds = null;
        if (!IsAdminUser() && CurrentUser.Id.HasValue)
        {
            visibleTeacherIds = await GetVisibleTeacherReferenceIdsAsync(CurrentUser.Id.Value);
            employees = employees
                .Where(x => visibleTeacherIds.Contains(x.Id) ||
                            (x.UserId.HasValue && visibleTeacherIds.Contains(x.UserId.Value)))
                .ToList();
        }
        if (academicMediumId.HasValue && academicMediumId.Value != Guid.Empty)
        {
            employees = employees
                .Where(x =>
                    contextTeacherUserIds.Contains(x.Id) ||
                    (x.UserId.HasValue && contextTeacherUserIds.Contains(x.UserId.Value)))
                .ToList();
        }

        var workloadCounts = await ReadWorkloadCountsAsync(date, employees.SelectMany(employee => GetTeacherReferenceIds(employee, null)).Distinct().ToArray(), academicMediumId);
        return employees
            .Select(employee =>
            {
                var workload = CountEmployeeWorkload(workloadCounts, employee);
                var count = workload.Today;
                return new SuggestedTeacherDto
                {
                    TeacherId = employee.Id,
                    TeacherName = employee.EmployeeName,
                    DepartmentName = employee.Department ?? string.Empty,
                    TodaySubstitutionCount = count,
                    WeekSubstitutionCount = workload.Week,
                    MonthSubstitutionCount = workload.Month,
                    LoadStatus = count >= 3 ? "High" : count >= 1 ? "Medium" : "Low",
                    Score = Math.Max(0, 100 - count * 15),
                    FreePeriods = Math.Max(0, 6 - count),
                    RecommendationReason = "Current substitution workload snapshot."
                };
            })
            .OrderByDescending(x => x.TodaySubstitutionCount)
            .ThenBy(x => x.TeacherName)
            .Take(10)
            .ToList();
    }

    private sealed record WorkloadCounts(int Today, int Week, int Month);

    private async Task<Dictionary<Guid, WorkloadCounts>> ReadWorkloadCountsAsync(DateTime date, Guid[] teacherIds, Guid? academicMediumId = null)
    {
        var day = date.Date;
        var weekStart = day.AddDays(-((int)day.DayOfWeek + 6) % 7);
        var weekEnd = weekStart.AddDays(7);
        var monthStart = new DateTime(day.Year, day.Month, 1, 0, 0, 0, day.Kind);
        var monthEnd = monthStart.AddMonths(1);
        var start = weekStart < monthStart ? weekStart : monthStart;
        var end = weekEnd > monthEnd ? weekEnd : monthEnd;
        var query = (await substitutionRepository.GetQueryableAsync()).Where(row => row.SubstituteTeacherId.HasValue &&
            teacherIds.Contains(row.SubstituteTeacherId.Value) && row.Date >= start && row.Date < end &&
            row.Status != SubstitutionStatus.Cancelled && row.Status != SubstitutionStatus.Rejected && row.Status != SubstitutionStatus.Expired);
        if (academicMediumId.HasValue && academicMediumId.Value != Guid.Empty)
        {
            var subjects = await GetSubjectIdsForAcademicMediumAsync(academicMediumId);
            query = query.Where(row => row.SubjectId.HasValue && subjects.Contains(row.SubjectId.Value));
        }
        var rows = await AsyncExecuter.ToListAsync(query.GroupBy(row => row.SubstituteTeacherId!.Value).Select(group => new
        {
            TeacherId = group.Key,
            Today = group.Count(row => row.Date == day),
            Week = group.Count(row => row.Date >= weekStart && row.Date < weekEnd),
            Month = group.Count(row => row.Date >= monthStart && row.Date < monthEnd)
        }));
        return rows.ToDictionary(row => row.TeacherId, row => new WorkloadCounts(row.Today, row.Week, row.Month));
    }

    private static WorkloadCounts CountEmployeeWorkload(Dictionary<Guid, WorkloadCounts> counts, Employee employee)
    {
        var primary = counts.GetValueOrDefault(employee.Id) ?? new WorkloadCounts(0, 0, 0);
        if (!employee.UserId.HasValue || employee.UserId.Value == employee.Id || !counts.TryGetValue(employee.UserId.Value, out var legacy))
            return primary;
        return new WorkloadCounts(primary.Today + legacy.Today, primary.Week + legacy.Week, primary.Month + legacy.Month);
    }

    private static List<SubstitutionAnalyticsBreakdownDto> BuildBreakdown(
        IEnumerable<SubstitutionRequest> rows,
        Func<SubstitutionRequest, string> selector)
    {
        return rows
            .Select(selector)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .GroupBy(x => x)
            .OrderByDescending(x => x.Count())
            .ThenBy(x => x.Key)
            .Take(10)
            .Select(x => new SubstitutionAnalyticsBreakdownDto { Label = x.Key, Count = x.Count() })
            .ToList();
    }

    private static string EscapeCsv(string value) =>
        $"\"{value.Replace("\"", "\"\"")}\"";

    private bool IsAdminUser()
    {
        return CurrentUser.Roles.Any(role =>
            string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(role, "administrator", StringComparison.OrdinalIgnoreCase));
    }

    private async Task EnsureAdminAsync(string action)
    {
        if (!IsAdminUser() && !await HasClassTeacherAccessAsync())
        {
            throw new UserFriendlyException($"Only administrators can {action}.");
        }
    }

    private async Task EnsureCanViewSubstitutionAsync(SubstitutionRequest entity)
    {
        // A substitute assignment is an explicit resource-level grant and may
        // legitimately fall outside the teacher's normal class/division scope.
        if (await IsCurrentUserAssignedSubstituteAsync(entity))
        {
            return;
        }

        await userScopeAccessService.EnsureCurrentUserCanAccessAsync(entity, operation: "substitution-read");
        if (await HasClassTeacherAccessAsync())
        {
            return;
        }

        if (IsAdminUser() || !CurrentUser.Id.HasValue)
        {
            return;
        }

        var visibleTeacherIds = await GetVisibleTeacherReferenceIdsAsync(CurrentUser.Id.Value);
        var canView = (entity.OriginalTeacherId.HasValue && visibleTeacherIds.Contains(entity.OriginalTeacherId.Value)) ||
                      (entity.SubstituteTeacherId.HasValue && visibleTeacherIds.Contains(entity.SubstituteTeacherId.Value));
        if (!canView)
        {
            throw new Volo.Abp.Authorization.AbpAuthorizationException(
                "You are not authorized to view this substitution.");
        }
    }

    internal async Task EnsureCanViewNotificationSourceAsync(Guid id, CancellationToken cancellationToken)
    {
        var duty = await substitutionRepository.GetAsync(id, cancellationToken: cancellationToken);
        if (duty.TenantId == null || duty.TenantId != CurrentTenant.Id)
            throw new Volo.Abp.Authorization.AbpAuthorizationException();
        await EnsureCanViewSubstitutionAsync(duty);
    }

    private async Task<HashSet<Guid>> GetVisibleTeacherReferenceIdsAsync(Guid currentUserId)
    {
        var employees = await employeeRepository.GetListAsync();
        var currentEmployee = employees.FirstOrDefault(x => x.UserId == currentUserId);
        var visibleTeacherIds = new HashSet<Guid> { currentUserId };
        if (currentEmployee == null)
        {
            return visibleTeacherIds;
        }

        var visited = new HashSet<Guid>();
        var queue = new Queue<Guid>();
        queue.Enqueue(currentEmployee.Id);
        while (queue.Count > 0)
        {
            var managerId = queue.Dequeue();
            if (!visited.Add(managerId))
            {
                continue;
            }

            var manager = employees.First(x => x.Id == managerId);
            visibleTeacherIds.Add(manager.Id);
            if (manager.UserId.HasValue)
            {
                visibleTeacherIds.Add(manager.UserId.Value);
            }

            foreach (var employee in employees.Where(x => x.ReportingManagerId == managerId))
            {
                queue.Enqueue(employee.Id);
            }
        }

        return visibleTeacherIds;
    }

    private Task<bool> HasClassTeacherAccessAsync() =>
        CurrentUser.Id.HasValue
            ? classTeacherAccessService.HasAssignmentAsync(CurrentUser.Id.Value)
            : Task.FromResult(false);

    private async Task EnsureCanActAsSubstituteAsync(SubstitutionRequest entity)
    {
        if (IsAdminUser()) return;

        var currentUserId = CurrentUser.Id;
        if (!currentUserId.HasValue) throw new UserFriendlyException("Unauthorized.");

        if (!await IsCurrentUserAssignedSubstituteAsync(entity))
        {
            throw new UserFriendlyException("Only the assigned substitute teacher or administrators can perform this action.");
        }
    }

    private async Task<bool> IsCurrentUserAssignedSubstituteAsync(SubstitutionRequest entity)
    {
        if (!entity.SubstituteTeacherId.HasValue || !CurrentUser.Id.HasValue)
        {
            return false;
        }

        var employee = await ResolveCurrentEmployeeAsync();
        return GetTeacherReferenceIds(employee, CurrentUser.Id)
            .Contains(entity.SubstituteTeacherId.Value);
    }
}


internal static class DoubleExtensions
{
    public static decimal ToDecimalSafe(this double value) =>
        double.IsNaN(value) || double.IsInfinity(value) ? 0 : Convert.ToDecimal(value);
}
