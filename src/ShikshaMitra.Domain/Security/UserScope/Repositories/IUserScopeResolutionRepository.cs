using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.Security.UserScope;

public sealed record ScopeReportingEmployee(Guid Id, Guid? UserId, Guid? ReportingManagerId);

/// <summary>Tenant-filtered projections for authorization, without employee profile graphs.</summary>
public interface IUserScopeResolutionRepository
{
    Task<bool> HasActiveTenantWideAssignmentAsync(Guid userId, CancellationToken cancellationToken = default);
	Task<List<Guid>> GetActiveUserIdsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default);
	Task<Dictionary<Guid, List<string>>> GetActiveRoleNamesByUserIdsAsync(
		IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default);
    Task<List<string>?> GetRoleNamesAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<Dictionary<Guid, List<string>>> GetRoleNamesByUserIdsAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default);
	/// <summary>Returns null when the user has no unique employee record.</summary>
	Task<bool?> FindReporteeStatusAsync(Guid userId, CancellationToken cancellationToken = default);
	Task<bool> HasClassTeacherAssignmentAsync(Guid userId, Guid? academicYearId, CancellationToken cancellationToken = default);
    Task<List<ScopeReportingEmployee>> GetReportingHierarchyAsync(CancellationToken cancellationToken = default);
    Task<List<UserScopeAssignment>> GetAssignmentsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default);
}
