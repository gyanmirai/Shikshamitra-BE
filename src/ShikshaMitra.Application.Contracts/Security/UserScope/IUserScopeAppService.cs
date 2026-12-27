using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Security.UserScope;

/// <summary>
/// Application service interface for user scope management.
/// </summary>
public interface IUserScopeAppService : IApplicationService
{
    /// <summary>
    /// Assigns a scope to a user or role.
    /// </summary>
    /// <param name="input">Scope assignment details</param>
    /// <returns>Created scope assignment</returns>
    Task<UserScopeAssignmentDto> AssignScopeAsync(CreateUserScopeAssignmentDto input);

    /// <summary>
    /// Bulk assigns scope to multiple users with explicit hierarchy path rows.
    /// Creates one assignment per user and per supplied scope row.
    /// For example: 2 users × 3 scope rows = 6 assignments.
    ///
    /// IMPORTANT - ACADEMIC-YEAR-SCOPED OVERWRITE STRATEGY:
    /// This operation first DELETES existing scope assignments for the specified users
    /// only within the supplied AcademicYearId, then creates the new assignments.
    /// Assignments for other academic years are preserved.
    ///
    /// The entire operation is transactional - either all operations (delete + create) succeed or none are applied.
    /// </summary>
    /// <param name="input">Bulk assignment details with one academic year and explicit scope path rows</param>
    /// <returns>Result containing deleted count, created count, and affected users</returns>
    Task<BulkScopeAssignmentResultDto> BulkAssignAsync(BulkScopeAssignmentDto input);

    /// <summary>Reads active direct manual assignments within one academic year for editing.</summary>
    Task<ManualAcademicScopeDto> GetManualAcademicScopeAsync(Guid userId, Guid academicYearId);

    /// <summary>Replaces one user's active manual assignments against a current revision.</summary>
    Task<BulkScopeAssignmentResultDto> UpdateManualAcademicScopeAsync(UpdateManualAcademicScopeDto input);

    /// <summary>
    /// Revokes a specific scope assignment.
    /// </summary>
    /// <param name="id">Scope assignment ID</param>
    Task RevokeScopeAsync(Guid id);

    /// <summary>
    /// Revokes all scope assignments for a specific user.
    /// </summary>
    /// <param name="userId">User ID</param>
    Task RevokeUserScopesAsync(Guid userId);

    /// <summary>
    /// Gets the complete scope information for a user.
    /// Includes all assignments and effective scope.
    /// </summary>
    /// <param name="userId">User ID</param>
    /// <returns>User scope details</returns>
    Task<UserScopeDto> GetUserScopeAsync(Guid userId);

    /// <summary>
    /// Gets the user's scope as a fully resolved hierarchy for frontend display.
    /// This endpoint is optimized for UI consumption with explicit access flags at each level.
    /// Use this when you need to display the complete organizational structure with permissions.
    /// Returns the full hierarchy tree with HasAccess flags indicating what the user can access.
    /// </summary>
    /// <param name="userId">User ID</param>
    /// <param name="academicYearId">Optional: Filter hierarchy to a specific academic year to reduce response size</param>
    /// <returns>Fully resolved scope hierarchy with access indicators</returns>
    Task<UserScopeHierarchyDto> GetUserScopeHierarchyAsync(Guid userId, Guid? academicYearId = null, bool yearsOnly = false);

    /// <summary>
    /// Gets all users who have access to a specific division.
    /// </summary>
    /// <param name="divisionId">Division ID</param>
    /// <returns>List of user IDs with access</returns>
    Task<List<Guid>> GetUsersByDivisionAsync(Guid divisionId);

    /// <summary>
    /// Gets all users who have access to a specific standard/class.
    /// </summary>
    /// <param name="standardId">Standard/Class ID</param>
    /// <returns>List of user IDs with access</returns>
    Task<List<Guid>> GetUsersByStandardAsync(Guid standardId);

    /// <summary>
    /// Gets all scope assignments (for admin panel).
    /// </summary>
    /// <param name="userId">Optional: Filter by user ID</param>
    /// <param name="roleName">Optional: Filter by role name</param>
    /// <returns>List of scope assignments</returns>
    Task<List<UserScopeAssignmentDto>> GetAllAssignmentsAsync(Guid? userId = null, string? roleName = null);

    /// <summary>
    /// Activates a scope assignment.
    /// </summary>
    /// <param name="id">Scope assignment ID</param>
    Task ActivateScopeAsync(Guid id);

    /// <summary>
    /// Deactivates a scope assignment (soft disable without deleting).
    /// </summary>
    /// <param name="id">Scope assignment ID</param>
    Task DeactivateScopeAsync(Guid id);

    /// <summary>
    /// Updates the description of a scope assignment.
    /// </summary>
    /// <param name="id">Scope assignment ID</param>
    /// <param name="description">New description</param>
    Task UpdateDescriptionAsync(Guid id, string description);
}
