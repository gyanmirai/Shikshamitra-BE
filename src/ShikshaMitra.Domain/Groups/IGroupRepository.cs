using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.HR.Policies;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Groups;

/// <summary>
/// Repository interface for Group entity
/// </summary>
public interface IGroupRepository : IRepository<Group, Guid>
{
    Task<List<HrPolicyGroupChange>> ReadPolicyChangesAsync(Guid year, DateOnly from, Guid[]? employees = null,
        Guid? group = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a group with all related entities (rules and members)
    /// </summary>
    Task<Group?> GetWithDetailsAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets all groups with their details for a tenant
    /// </summary>
    Task<List<Group>> GetListWithDetailsAsync(
        Guid academicYearId,
        string? filter = null,
        int skipCount = 0,
        int maxResultCount = int.MaxValue,
        CancellationToken cancellationToken = default,
        Guid[]? audienceGroupIds = null);

    /// <summary>
    /// Gets the given groups with only their staff rules and staff members, which is all that staff matching uses
    /// </summary>
    Task<List<Group>> GetListForStaffMatchingAsync(
        Guid academicYearId,
        Guid[] groupIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the total count of groups matching the filter
    /// </summary>
    Task<long> GetCountAsync(
        Guid academicYearId,
        string? filter = null,
        CancellationToken cancellationToken = default,
        Guid[]? audienceGroupIds = null);

    /// <summary>
    /// Gets schedule documents that may reference the requested groups.
    /// </summary>
    Task<List<string>> GetScheduleAudienceDocumentsAsync(
        Guid? tenantId,
        Guid academicYearId,
        string[] groupKeys,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks if a group with the given name exists
    /// </summary>
    Task<bool> ExistsByNameAsync(
        Guid academicYearId,
        string name,
        Guid? excludeId = null,
        CancellationToken cancellationToken = default);
}
