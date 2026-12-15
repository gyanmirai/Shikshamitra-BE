using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Application.Contracts.Groups;
using ShikshaMitra.Groups;
using ShikshaMitra.Security.Permissions;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Entities;

namespace ShikshaMitra.Application.Groups;

public partial class GroupAppService
{
    [Authorize(ShikshaMitraPermissions.Group.View)]
    public async Task<PagedResultDto<GroupAudienceRosterMemberDto>> GetAudienceRosterAsync(
        Guid groupId, GetGroupAudienceRosterDto input)
    {
        var group = await _groupRepository.GetWithDetailsAsync(groupId)
            ?? throw new EntityNotFoundException(typeof(Group), groupId);

        await CheckRuleAccessAsync(group.GetRuleBasedStudentRules().Select(rule => rule.Field),
            group.GetRuleBasedEmployeeRules().Select(rule => rule.Field));

        var search = input.Search?.Trim().ToLowerInvariant();
        var students = input.MemberType == GroupMemberType.Employee
            ? null
            : SearchAudience(await GetStudentRosterQueryAsync(group), search);
        var employees = input.MemberType == GroupMemberType.Student
            ? null
            : SearchAudience(await GetEmployeeRosterQueryAsync(group), search);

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
        var students = await _studentRepository.GetQueryableAsync();

        return students.Where(student => Enumerable.Contains(ids, student.Id))
            .Select(student => new GroupAudienceRosterMemberDto
            {
                Id = student.Id,
                MemberType = GroupMemberType.Student,
                DisplayName = ((student.FirstName ?? "") +
                    (string.IsNullOrEmpty(student.MiddleName) ? "" : " " + student.MiddleName) +
                    " " + (student.LastName ?? "")).Trim(),
                Identifier = student.GrNo.HasValue ? student.GrNo.Value.ToString() : null,
                StandardName = student.Standard == null ? null : student.Standard.Name,
                DivisionName = student.Division == null ? null : student.Division.Name,
                IsDirect = Enumerable.Contains(directIds, student.Id)
            });
    }

    private async Task<IQueryable<GroupAudienceRosterMemberDto>> GetEmployeeRosterQueryAsync(Group group)
    {
        var ids = (await ResolveEmployeeMemberIdsAsync(group)).ToArray();
        var directIds = GetDirectRosterIds(group, GroupMemberType.Employee);
        var employees = await _employeeRepository.GetQueryableAsync();

        return employees.Where(employee => Enumerable.Contains(ids, employee.Id))
            .Select(employee => new GroupAudienceRosterMemberDto
            {
                Id = employee.Id,
                MemberType = GroupMemberType.Employee,
                DisplayName = ((employee.FirstName ?? "") +
                    (string.IsNullOrEmpty(employee.MiddleName) ? "" : " " + employee.MiddleName) +
                    " " + (employee.LastName ?? "")).Trim(),
                Identifier = employee.EmployeeCode,
                Designation = employee.Designation,
                IsDirect = Enumerable.Contains(directIds, employee.Id)
            });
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
                (member.Identifier != null && member.Identifier.ToLower().Contains(search)));

    private Task<List<GroupAudienceRosterMemberDto>> ReadRosterPageAsync(
        IQueryable<GroupAudienceRosterMemberDto> query, int skip, int take) =>
        AsyncExecuter.ToListAsync(query.OrderBy(member => member.DisplayName).ThenBy(member => member.Id)
            .Skip(skip).Take(take));
}
