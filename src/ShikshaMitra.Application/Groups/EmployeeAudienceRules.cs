using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Application.Contracts.Groups;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Search;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Application.Groups;

[RemoteService(false)]
public class EmployeeAudienceRules(IUserScopeAccessService scopes, HrEmployeeScopeQueryService hrQuery,
    EmployeeSearchVisibilityService employeeVisibility)
    : ApplicationService
{
    internal static bool IsProfileField(EmployeeRuleField field) =>
        RuleFieldsAppService.EmployeeProfileFields.Any(metadata => metadata.FieldValue == (int)field);

    internal static bool IsAttendanceField(EmployeeRuleField field) => field is
        EmployeeRuleField.EmployeeRecordedLeaveOn or EmployeeRuleField.EmployeeMissingPunchOn;

    internal async Task<IQueryable<Employee>> ApplyAsync(IQueryable<Employee> employees,
        List<EmployeeRuleDto> rules, Func<EmployeeRuleField, string> fieldMapper)
    {
        var groups = AudienceRuleLogic.SplitOrGroups(rules, rule => rule.Conjunction);
        if (groups.Count <= 1)
            return await ApplyScopeAndAttendanceAsync(RuleQueryBuilder.ApplyEmployeeRules(employees, rules, fieldMapper), rules);

        if (rules.Any(rule => IsProfileField(rule.Field)))
        {
            if (!await AuthorizationService.IsGrantedAsync(RuleFieldsAppService.StaffRecordsView))
                return employees.Where(_ => false);
            employees = await employeeVisibility.ApplyVisibilityScopeAsync(employees);
        }

        if (rules.Any(rule => IsAttendanceField(rule.Field)) &&
            !await AuthorizationService.IsGrantedAsync(RuleFieldsAppService.EmployeeAttendanceView))
            return employees.Where(_ => false);

        IQueryable<Guid>? matchingIds = null;
        foreach (var group in groups)
        {
            var candidates = RuleQueryBuilder.ApplyEmployeeRules(employees, group, fieldMapper);
            var matched = (await ApplyScopeAndAttendanceAsync(candidates, group)).Select(employee => employee.Id);
            matchingIds = matchingIds == null ? matched : matchingIds.Concat(matched);
        }

        return employees.Where(employee => matchingIds!.Contains(employee.Id));
    }

    private async Task<IQueryable<Employee>> ApplyScopeAndAttendanceAsync(IQueryable<Employee> employees,
        List<EmployeeRuleDto> rules)
    {
        if (rules.Any(rule => IsProfileField(rule.Field)))
        {
            if (!await AuthorizationService.IsGrantedAsync(RuleFieldsAppService.StaffRecordsView))
                return employees.Where(_ => false);
            employees = await employeeVisibility.ApplyVisibilityScopeAsync(employees);
        }
        var attendanceRules = rules.Where(rule => IsAttendanceField(rule.Field)).ToList();
        if (attendanceRules.Count == 0) return employees;
        if (!await AuthorizationService.IsGrantedAsync(RuleFieldsAppService.EmployeeAttendanceView))
            return employees.Where(_ => false);

        var attendance = await hrQuery.BuildScopedAttendanceQueryAsync(await scopes.GetCurrentUserScopeAsync());
        foreach (var rule in attendanceRules)
        {
            var date = DateOnly.ParseExact(rule.Value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            var records = attendance.Where(record => record.AttendanceDate == date);
            var matchingIds = (rule.Field == EmployeeRuleField.EmployeeRecordedLeaveOn
                ? records.Where(record => record.StatusType == EmployeeAttendanceStatusType.HalfDayLeave ||
                    record.StatusType == EmployeeAttendanceStatusType.FullDayLeave)
                : records.Where(record => record.StatusType == EmployeeAttendanceStatusType.Present &&
                    record.TimeIn.HasValue != record.TimeOut.HasValue))
                .Select(record => record.EmployeeId);
            employees = employees.Where(employee => matchingIds.Contains(employee.Id));
        }
        return employees;
    }
}
