using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Application.Contracts.Groups;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Search;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Entities;

namespace ShikshaMitra.Application.Groups;

public partial class GroupAppService
{
    [Authorize(ShikshaMitraPermissions.Group.View)]
    public async Task<PagedResultDto<GroupAudienceRosterMemberDto>> GetAudienceRosterAsync(
        Guid groupId, GetGroupAudienceRosterDto input)
    {
        var group = await _groupRepository.Value.GetWithDetailsAsync(groupId)
            ?? throw new EntityNotFoundException(typeof(Group), groupId);

        await CheckRuleAccessAsync(group.GetRuleBasedStudentRules().Select(rule => rule.Field),
            group.GetRuleBasedEmployeeRules().Select(rule => rule.Field));

        var roster = await ReadAudienceRosterAsync(group, input);
        await AddStudentContactDetailsAsync(roster.Items, group.AcademicYearId);
        await AddEmployeeContactDetailsAsync(roster.Items);
        return roster;
    }

    [Authorize(ShikshaMitraPermissions.Group.View)]
    public async Task<PagedResultDto<GroupAudienceRosterMemberDto>> PreviewAudienceRosterAsync(
        Guid academicYearId, GroupAudienceDto input, GetGroupAudienceRosterDto page)
    {
        await CheckAudienceEditingAccessAsync(academicYearId);
        var draft = await CreateRosterDraftAsync(academicYearId, new GroupAudienceDto
        {
            RuleBased = input.RuleBased,
            ExcludedStudentIds = input.ExcludedStudentIds,
            ExcludedEmployeeIds = input.ExcludedEmployeeIds,
        });
        return await ReadAudienceRosterAsync(draft, page);
    }

    [Authorize(ShikshaMitraPermissions.Group.View)]
    public async Task<List<Guid>> PreviewStudentIdsAsync(Guid academicYearId, GroupAudienceDto input)
    {
        await CheckAudienceEditingAccessAsync(academicYearId);
        var draft = await CreateRosterDraftAsync(academicYearId, new GroupAudienceDto { RuleBased = input.RuleBased });
        return await ResolveStudentMemberIdsAsync(draft);
    }

    [Authorize(ShikshaMitraPermissions.Group.View)]
    public async Task<PagedResultDto<GroupAudienceRosterMemberDto>> SearchExtraMembersAsync(
        Guid academicYearId, GetGroupAudienceRosterDto input)
    {
        await CheckAudienceEditingAccessAsync(academicYearId);
        var search = input.Search?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(search))
            return new PagedResultDto<GroupAudienceRosterMemberDto>(0, []);

        var students = input.MemberType == GroupMemberType.Employee
            ? null : await GetSearchableStudentsAsync(academicYearId);
        var employees = input.MemberType == GroupMemberType.Student
            ? null : await GetSearchableEmployeesAsync();
        foreach (var term in search.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (students != null)
                students = SearchAudience(students, term);
            if (employees != null)
                employees = SearchAudience(employees, term);
        }

        return await ReadAudiencePageAsync(students, employees, input);
    }

    private async Task CheckAudienceEditingAccessAsync(Guid academicYearId)
    {
        if (!await AuthorizationService.IsGrantedAsync(ShikshaMitraPermissions.Group.Add))
            await AuthorizationService.CheckAsync(ShikshaMitraPermissions.Group.Edit);
        CheckAcademicYear(academicYearId);
    }

    private async Task<Group> CreateRosterDraftAsync(Guid academicYearId, GroupAudienceDto rules)
    {
        await ValidateConfiguredRulesAsync(rules);
        var draft = Group.Create(GuidGenerator.Create(), CurrentTenant.Id, academicYearId, "Audience preview", null);
        await ApplyAudienceAsync(draft, rules);
        return draft;
    }

    private async Task<IQueryable<GroupAudienceRosterMemberDto>?> GetSearchableStudentsAsync(Guid academicYearId)
    {
        if (!await AuthorizationService.IsGrantedAsync(RuleFieldsAppService.StudentRecordsView))
            return null;
        var roles = await LazyServiceProvider.LazyGetRequiredService<StudentRecordsAccessService>()
            .GetDatabaseRoleNamesAsync();
        var policy = await LazyServiceProvider.LazyGetRequiredService<StudentRecordsPolicyResolver>()
            .ResolveAsync(academicYearId);
        if (policy.Policy.IsMasked("Identity", roles))
            return null;

        var students = (await _studentRepository.Value.GetQueryableAsync())
            .Where(student => student.AcademicYearId == academicYearId);
        var scoped = await LazyServiceProvider.LazyGetRequiredService<StudentScopeAccessService>()
            .ApplyCurrentUserScopeAsync(students);
        return ProjectStudentRoster(scoped, []);
    }

    private async Task<IQueryable<GroupAudienceRosterMemberDto>?> GetSearchableEmployeesAsync()
    {
        if (!await AuthorizationService.IsGrantedAsync(RuleFieldsAppService.StaffRecordsView))
            return null;
        var employees = (await _employeeRepository.GetQueryableAsync()).Where(IsActiveEmployeeExpression());
        var scoped = await LazyServiceProvider.LazyGetRequiredService<EmployeeSearchVisibilityService>()
            .ApplyVisibilityScopeAsync(employees);
        return ProjectEmployeeRoster(scoped, []);
    }

    private async Task<PagedResultDto<GroupAudienceRosterMemberDto>> ReadAudienceRosterAsync(
        Group group, GetGroupAudienceRosterDto input)
    {
        var search = input.Search?.Trim().ToLowerInvariant();
        var students = input.MemberType == GroupMemberType.Employee
            ? null
            : SearchAudience(await GetStudentRosterQueryAsync(group), search);
        var employees = input.MemberType == GroupMemberType.Student
            ? null
            : SearchAudience(await GetEmployeeRosterQueryAsync(group), search);
        return await ReadAudiencePageAsync(students, employees, input);
    }

    private async Task<PagedResultDto<GroupAudienceRosterMemberDto>> ReadAudiencePageAsync(
        IQueryable<GroupAudienceRosterMemberDto>? students, IQueryable<GroupAudienceRosterMemberDto>? employees,
        GetGroupAudienceRosterDto input)
    {
        var filters = ReadAudienceColumnFilters(input.ColumnFilters);
        students = students == null ? null : ApplyAudienceColumnFilters(students, filters);
        employees = employees == null ? null : ApplyAudienceColumnFilters(employees, filters);

        if (!string.IsNullOrWhiteSpace(input.Sorting))
        {
            var combined = students != null && employees != null ? students.Concat(employees) : students ?? employees;
            if (combined == null)
                return new PagedResultDto<GroupAudienceRosterMemberDto>(0, []);

            var ordered = OrderAudienceRoster(combined, input.Sorting);
            var total = await AsyncExecuter.LongCountAsync(combined);
            var sortedPage = await AsyncExecuter.ToListAsync(ordered.Skip(input.SkipCount).Take(input.MaxResultCount));
            return new PagedResultDto<GroupAudienceRosterMemberDto>(total, sortedPage);
        }

        // The combined view lists students first, then employees, with stable ordering inside each type.
        var studentCount = students == null ? 0 : await AsyncExecuter.CountAsync(students);
        var employeeCount = employees == null ? 0 : await AsyncExecuter.CountAsync(employees);
        var page = students != null && input.SkipCount < studentCount
            ? await ReadRosterPageAsync(students, input.SkipCount, input.MaxResultCount)
            : [];

        var employeeSkip = Math.Max(0, input.SkipCount - studentCount);
        if (employees != null && page.Count < input.MaxResultCount && employeeSkip < employeeCount)
        {
            page.AddRange(await ReadRosterPageAsync(employees, employeeSkip, input.MaxResultCount - page.Count));
        }

        return new PagedResultDto<GroupAudienceRosterMemberDto>((long)studentCount + employeeCount, page);
    }

    private async Task<IQueryable<GroupAudienceRosterMemberDto>> GetStudentRosterQueryAsync(Group group)
    {
        var ids = (await ResolveStudentMemberIdsAsync(group)).ToArray();
        var directIds = GetDirectRosterIds(group, GroupMemberType.Student);
        var students = await _studentRepository.Value.GetQueryableAsync();
        return ProjectStudentRoster(students.Where(student => Enumerable.Contains(ids, student.Id)), directIds);
    }

    private static IQueryable<GroupAudienceRosterMemberDto> ProjectStudentRoster(
        IQueryable<Student> students, Guid[] directIds) =>
        students.Select(student => new GroupAudienceRosterMemberDto
            {
                Id = student.Id,
                MemberType = GroupMemberType.Student,
                DisplayName = ((student.FirstName ?? "") +
                    (string.IsNullOrEmpty(student.MiddleName) ? "" : " " + student.MiddleName) +
                    " " + (student.LastName ?? "")).Trim(),
                Identifier = student.GrNo.HasValue ? student.GrNo.Value.ToString() : null,
                AcademicBoardName = student.AcademicBoard == null ? null :
                    student.AcademicBoard.Type == EducationBoardType.CBSE ? nameof(EducationBoardType.CBSE) :
                    student.AcademicBoard.Type == EducationBoardType.GSEB ? nameof(EducationBoardType.GSEB) : null,
                AcademicMediumName = student.AcademicMedium == null ? null : student.AcademicMedium.Name,
                GrNumber = student.GrNumber,
                RollNumber = student.RollNo.HasValue ? student.RollNo.Value.ToString() : null,
                StandardName = student.Standard == null ? null : student.Standard.Name,
                DivisionName = student.Division == null ? null : student.Division.Name,
                Designation = null,
                RoleName = null,
                IsDirect = directIds.Length != 0 && Enumerable.Contains(directIds, student.Id)
            });

    private async Task<IQueryable<GroupAudienceRosterMemberDto>> GetEmployeeRosterQueryAsync(Group group)
    {
        var ids = (await ResolveEmployeeMemberIdsAsync(group)).ToArray();
        var directIds = GetDirectRosterIds(group, GroupMemberType.Employee);
        var employees = await _employeeRepository.GetQueryableAsync();
        return ProjectEmployeeRoster(employees.Where(employee => Enumerable.Contains(ids, employee.Id)), directIds);
    }

    private static IQueryable<GroupAudienceRosterMemberDto> ProjectEmployeeRoster(
        IQueryable<Employee> employees, Guid[] directIds) =>
        employees.Select(employee => new GroupAudienceRosterMemberDto
            {
                Id = employee.Id,
                MemberType = GroupMemberType.Employee,
                DisplayName = ((employee.FirstName ?? "") +
                    (string.IsNullOrEmpty(employee.MiddleName) ? "" : " " + employee.MiddleName) +
                    " " + (employee.LastName ?? "")).Trim(),
                Identifier = employee.EmployeeCode,
                AcademicBoardName = null,
                AcademicMediumName = null,
                GrNumber = null,
                RollNumber = null,
                StandardName = null,
                DivisionName = null,
                Designation = employee.Designation,
                RoleName = employee.Role == null ? null : employee.Role.Name,
                IsDirect = directIds.Length != 0 && Enumerable.Contains(directIds, employee.Id)
            });

    private async Task AddStudentContactDetailsAsync(
        IReadOnlyCollection<GroupAudienceRosterMemberDto> page, Guid groupYearId)
    {
        var roster = page.Where(member => member.MemberType == GroupMemberType.Student)
            .ToDictionary(member => member.Id);
        if (roster.Count == 0 || !await AuthorizationService.IsGrantedAsync(RuleFieldsAppService.StudentRecordsView))
            return;

        var ids = roster.Keys.ToArray();
        var students = (await _studentRepository.Value.GetQueryableAsync())
            .Where(student => Enumerable.Contains(ids, student.Id) && student.ContactDetail != null);
        var scoped = await LazyServiceProvider.LazyGetRequiredService<StudentScopeAccessService>()
            .ApplyCurrentUserScopeAsync(students);
        var contacts = await AsyncExecuter.ToListAsync(scoped.Select(student => new
        {
            student.Id,
            student.AcademicYearId,
            student.ContactDetail!.PrimaryContactNo,
            student.ContactDetail!.Email
        }));
        if (contacts.Count == 0)
            return;

        var roles = await LazyServiceProvider.LazyGetRequiredService<StudentRecordsAccessService>()
            .GetDatabaseRoleNamesAsync();
        var yearIds = contacts.Select(contact => contact.AcademicYearId ?? groupYearId)
            .Append(groupYearId).Distinct().ToArray();
        var (defaultPolicy, yearPolicies) = await LazyServiceProvider
            .LazyGetRequiredService<StudentRecordsPolicyResolver>().ResolvePoliciesAsync(yearIds);
        if (StudentRecordVisibility.IsMasked(yearPolicies[groupYearId], "general", roles))
            return;

        foreach (var contact in contacts)
        {
            var policy = contact.AcademicYearId is { } yearId ? yearPolicies[yearId] : defaultPolicy;
            if (StudentRecordVisibility.IsMasked(policy, "general", roles))
                continue;

            roster[contact.Id].MobileNumber = contact.PrimaryContactNo;
            roster[contact.Id].Email = contact.Email;
        }
    }

    private async Task AddEmployeeContactDetailsAsync(IReadOnlyCollection<GroupAudienceRosterMemberDto> page)
    {
        var roster = page.Where(member => member.MemberType == GroupMemberType.Employee)
            .ToDictionary(member => member.Id);
        if (roster.Count == 0 || !await AuthorizationService.IsGrantedAsync(RuleFieldsAppService.StaffRecordsView))
            return;

        var ids = roster.Keys.ToArray();
        var employees = (await _employeeRepository.GetQueryableAsync())
            .Where(employee => Enumerable.Contains(ids, employee.Id));
        var scoped = await LazyServiceProvider.LazyGetRequiredService<EmployeeSearchVisibilityService>()
            .ApplyVisibilityScopeAsync(employees);
        var contacts = await AsyncExecuter.ToListAsync(scoped.Select(employee => new
        {
            employee.Id,
            employee.MobileNo,
            employee.Email
        }));
        foreach (var contact in contacts)
        {
            roster[contact.Id].MobileNumber = contact.MobileNo;
            roster[contact.Id].Email = contact.Email;
        }
    }

    private static Guid[] GetDirectRosterIds(Group group, GroupMemberType memberType) =>
        group.Members.Where(member => member.MemberType == memberType)
            .Select(member => member.MemberId)
            .ToArray();

    private static IQueryable<GroupAudienceRosterMemberDto> SearchAudience(
        IQueryable<GroupAudienceRosterMemberDto> query, string? search) =>
        string.IsNullOrEmpty(search)
            ? query
            : query.Where(member => member.DisplayName.ToLower().Contains(search) ||
                (member.Identifier != null && member.Identifier.ToLower().Contains(search)) ||
                (member.GrNumber != null && member.GrNumber.ToLower().Contains(search)) ||
                (member.RollNumber != null && member.RollNumber.Contains(search)));

    private Task<List<GroupAudienceRosterMemberDto>> ReadRosterPageAsync(
        IQueryable<GroupAudienceRosterMemberDto> query, int skip, int take) =>
        AsyncExecuter.ToListAsync(query.OrderBy(member => member.DisplayName).ThenBy(member => member.Id)
            .Skip(skip).Take(take));
}
