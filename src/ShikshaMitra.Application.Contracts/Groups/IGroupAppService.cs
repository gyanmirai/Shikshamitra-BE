using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Application.Contracts.Groups;

/// <summary>
/// Application service interface for Group management
/// </summary>
public interface IGroupAppService : IApplicationService
{
    /// <summary>
    /// Gets a group by ID with full details
    /// </summary>
    Task<GroupDto> GetAsync(Guid id);

    /// <summary>
    /// Gets paginated list of groups with filters
    /// </summary>
    Task<PagedResultDto<GroupDto>> GetListAsync(GetGroupListRequestDto input);

    Task ValidateDetailsAsync(Guid academicYearId, Guid? groupId, GroupDetailsDto input);

    Task<GroupAudiencePreviewDto> PreviewAudienceAsync(Guid academicYearId, GroupAudienceDto input);

    Task<PagedResultDto<GroupAudienceRosterMemberDto>> PreviewAudienceRosterAsync(
        Guid academicYearId, GroupAudienceDto input, GetGroupAudienceRosterDto page);

    Task<List<Guid>> PreviewStudentIdsAsync(Guid academicYearId, GroupAudienceDto input);

    Task<PagedResultDto<GroupAudienceRosterMemberDto>> SearchExtraMembersAsync(
        Guid academicYearId, GetGroupAudienceRosterDto input);

    Task<PagedResultDto<RuleFieldOptionDto>> GetRuleValuesAsync(GetGroupRuleValuesDto input);

    /// <summary>
    /// Creates a new group
    /// </summary>
    /// <param name="academicYearId">Academic Year ID from query parameter</param>
    /// <param name="input">Group data</param>
    Task<GroupDto> CreateAsync(Guid academicYearId, CreateUpdateGroupDto input);

    /// <summary>
    /// Updates an existing group
    /// </summary>
    /// <param name="id">Group ID</param>
    /// <param name="academicYearId">Academic Year ID from query parameter</param>
    /// <param name="input">Updated group data</param>
    Task<GroupDto> UpdateAsync(Guid id, Guid academicYearId, CreateUpdateGroupDto input);

    /// <summary>
    /// Deletes a group
    /// </summary>
    Task DeleteAsync(Guid id);

    /// <summary>
    /// Gets paginated list of users (students or employees) for name-based group selection
    /// </summary>
    Task<PagedResultDto<UserSelectionDto>> GetUsersForSelectionAsync(GetUsersForSelectionDto input);

    /// <summary>
    /// Resolves and returns all member user IDs for a group
    /// </summary>
    Task<List<Guid>> GetGroupMembersAsync(Guid groupId);

    /// <summary>Resolves students and employee accounts for communication delivery.</summary>
    Task<GroupAudienceMembers> GetGroupAudienceAsync(Guid groupId);

    Task<PagedResultDto<GroupAudienceRosterMemberDto>> GetAudienceRosterAsync(
        Guid groupId, GetGroupAudienceRosterDto input);

    /// <summary>
    /// Checks if a user belongs to any of the specified groups
    /// </summary>
    Task<bool> IsUserInGroupsAsync(Guid userId, List<Guid> groupIds);

    /// <summary>
    /// Gets the member count for a group
    /// </summary>
    Task<int> GetGroupMemberCountAsync(Guid groupId);

    /// <summary>
    /// Gets all group IDs that a user belongs to
    /// </summary>
    /// <param name="userId">The user ID to check</param>
    /// <param name="academicYearId">Optional academic year scope for calendar visibility checks</param>
    /// <returns>List of group IDs the user is a member of</returns>
    Task<List<Guid>> GetUserGroupIdsAsync(Guid userId, Guid? academicYearId = null);
}

public sealed record GroupAudienceMembers(IReadOnlyList<Guid> StudentIds, IReadOnlyList<Guid> EmployeeUserIds);
