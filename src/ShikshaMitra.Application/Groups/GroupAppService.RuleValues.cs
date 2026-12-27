using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Application.Contracts.Groups;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Employees.Search;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Authorization;
using Volo.Abp.Validation;

namespace ShikshaMitra.Application.Groups;

public partial class GroupAppService
{
    [Authorize(ShikshaMitraPermissions.Group.View)]
    public async Task<PagedResultDto<RuleFieldOptionDto>> GetRuleValuesAsync(GetGroupRuleValuesDto input)
    {
        if (!await AuthorizationService.IsGrantedAsync(ShikshaMitraPermissions.Group.Add))
            await AuthorizationService.CheckAsync(ShikshaMitraPermissions.Group.Edit);
        CheckAcademicYear(input.AcademicYearId);

        var query = input.MemberType == GroupMemberType.Student
            ? await GetStudentRuleValuesAsync(input)
            : await GetEmployeeRuleValuesAsync(input);
        var values = query.Where(value => value != null && value.Trim() != "").Select(value => value!.Trim());
        var search = input.Search?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(search))
            values = values.Where(value => value.ToLower().Contains(search));

        var distinct = values.Distinct();
        var count = await AsyncExecuter.CountAsync(distinct);
        var page = await AsyncExecuter.ToListAsync(distinct.OrderBy(value => value)
            .Skip(input.SkipCount).Take(input.MaxResultCount));
        return new PagedResultDto<RuleFieldOptionDto>(count,
            page.Select(value => new RuleFieldOptionDto { Value = value, Label = value }).ToList());
    }

    private async Task<IQueryable<string?>> GetStudentRuleValuesAsync(GetGroupRuleValuesDto input)
    {
        var field = (StudentRuleField)input.Field;
        await CheckRuleAccessAsync([field], []);
        if (field is StudentRuleField.PublishedExamName or StudentRuleField.PublishedExamGrade
            or StudentRuleField.LearningTaskTitle)
            return await _studentAudienceRules.Value.GetAcademicValueQueryAsync(input.AcademicYearId, field);

        await AuthorizationService.CheckAsync(RuleFieldsAppService.StudentRecordsView);
        if (field is StudentRuleField.Name or StudentRuleField.LastName)
        {
            var roles = await LazyServiceProvider.LazyGetRequiredService<StudentRecordsAccessService>()
                .GetDatabaseRoleNamesAsync();
            var policy = await LazyServiceProvider.LazyGetRequiredService<StudentRecordsPolicyResolver>()
                .ResolveAsync(input.AcademicYearId);
            if (policy.Policy.IsMasked("Identity", roles))
                throw new AbpAuthorizationException("Student names are hidden by the student records policy.");
        }

        var students = (await _studentRepository.Value.GetQueryableAsync())
            .Where(student => student.AcademicYearId == input.AcademicYearId);
        students = await LazyServiceProvider.LazyGetRequiredService<StudentScopeAccessService>()
            .ApplyCurrentUserScopeAsync(students);
        return field switch
        {
            StudentRuleField.Name => students.Select(student => student.FirstName),
            StudentRuleField.LastName => students.Select(student => student.LastName),
            StudentRuleField.House => (await _studentAudienceRules.Value.GetHouseRowsAsync(students, input.AcademicYearId))
                .Select(student => student.HouseName),
            _ => throw new AbpValidationException("This student field does not have searchable values."),
        };
    }

    private async Task<IQueryable<string?>> GetEmployeeRuleValuesAsync(GetGroupRuleValuesDto input)
    {
        var field = (EmployeeRuleField)input.Field;
        await AuthorizationService.CheckAsync(RuleFieldsAppService.StaffRecordsView);
        var employees = (await _employeeRepository.GetQueryableAsync()).Where(IsActiveEmployeeExpression());
        employees = await LazyServiceProvider.LazyGetRequiredService<EmployeeSearchVisibilityService>()
            .ApplyVisibilityScopeAsync(employees);
        return field switch
        {
            EmployeeRuleField.Name => employees.Select(employee => employee.FirstName),
            EmployeeRuleField.LastName => employees.Select(employee => employee.LastName),
            EmployeeRuleField.Department => employees.Select(employee => employee.Department),
            EmployeeRuleField.Designation => employees.Select(employee => employee.Designation),
            EmployeeRuleField.Shift => employees.Select(employee => employee.Shift!.ShiftName),
            EmployeeRuleField.ReportingManagerCode => employees.Select(employee => employee.ReportingManager!.EmployeeCode),
            _ => throw new AbpValidationException("This employee field does not have searchable values."),
        };
    }
}
