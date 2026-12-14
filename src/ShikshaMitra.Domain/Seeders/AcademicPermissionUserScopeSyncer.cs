using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups.AcademicYears;
using ShikshaMitra.TenantSettings.AcademicSetups.Divisions;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationMediums;
using ShikshaMitra.TenantSettings.AcademicSetups.Standards;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.Seeders;

public class AcademicPermissionUserScopeSyncer(
	IRepository<AcademicYearPermission, Guid> academicYearPermissionRepository,
	IRepository<EducationBoardPermission, Guid> educationBoardPermissionRepository,
	IRepository<EducationMediumPermission, Guid> educationMediumPermissionRepository,
	IRepository<EducationMediumStagePermission, Guid> educationMediumStagePermissionRepository,
	IRepository<StandardPermission, Guid> standardPermissionRepository,
	IRepository<DivisionPermission, Guid> divisionPermissionRepository,
	IRepository<EducationBoard, Guid> educationBoardRepository,
	IRepository<EducationMedium, Guid> educationMediumRepository,
	IRepository<EducationMediumStage, Guid> educationMediumStageRepository,
	IRepository<Standard, Guid> standardRepository,
	IRepository<Division, Guid> divisionRepository,
	IRepository<ClassTeacher, Guid> classTeacherRepository,
	IRepository<Employee, Guid> employeeRepository,
	IRepository<UserScopeAssignment, Guid> userScopeRepository,
	IUserScopeService userScopeService,
	ILogger<AcademicPermissionUserScopeSyncer> logger)
	: DomainService
{
	private const string DerivedScopeDescription = "Derived from Academic Access.";
	private const string LegacyAcademicPermissionScopeDescription = "Derived from Academic Permissions.";

	public async Task<int> SyncAsync()
	{
		logger.LogInformation("[AcademicPermissionUserScopeSyncer] Starting sync.");
		var existingScopes = await userScopeRepository.GetListAsync();
		logger.LogInformation(
			"[AcademicPermissionUserScopeSyncer] Loaded existing scopes. Count={ExistingScopeCount}",
			existingScopes.Count);

		var desiredScopes = await BuildDesiredScopesAsync();
		logger.LogInformation(
			"[AcademicPermissionUserScopeSyncer] Built desired scopes. Count={DesiredScopeCount}",
			desiredScopes.Count);
		var changedUserIds = new HashSet<Guid>();
		await DeactivateObsoleteDerivedScopesAsync(existingScopes, desiredScopes, changedUserIds);

		// Manual assignments, including inactive records, are not synchronization-owned.
		var manualKeys = existingScopes.Where(x => !x.IsDeleted && x.UserId.HasValue && !IsDerivedScope(x))
			.Select(ScopeKey.FromAssignment).ToHashSet();
		var existingKeys = existingScopes
			.Where(x => x.IsActive && !x.IsDeleted && x.UserId.HasValue)
			.Select(ScopeKey.FromAssignment)
			.ToHashSet();
		var inactiveDerivedScopesByKey = existingScopes
			.Where(x =>
				!x.IsActive &&
				!x.IsDeleted &&
				x.UserId.HasValue &&
				IsDerivedScope(x))
			.GroupBy(ScopeKey.FromAssignment)
			.ToDictionary(x => x.Key, x => x.First());
		var assignmentsToInsert = new List<UserScopeAssignment>();

		foreach (var desiredScope in desiredScopes.Distinct())
		{
			if (existingKeys.Contains(desiredScope) || manualKeys.Contains(desiredScope))
			{
				continue;
			}

			if (inactiveDerivedScopesByKey.TryGetValue(desiredScope, out var inactiveScope))
			{
				inactiveScope.Activate().UpdateDescription(DerivedScopeDescription);
				await userScopeRepository.UpdateAsync(inactiveScope, autoSave: false);
				existingKeys.Add(desiredScope);
				changedUserIds.Add(desiredScope.UserId);
				continue;
			}

			existingKeys.Add(desiredScope);

			assignmentsToInsert.Add(new UserScopeAssignment(
				GuidGenerator.Create(),
				CurrentTenant.Id,
				userId: desiredScope.UserId,
				academicYearId: desiredScope.AcademicYearId,
				educationBoardId: desiredScope.EducationBoardId,
				educationMediumId: desiredScope.EducationMediumId,
				educationMediumStageId: desiredScope.EducationMediumStageId,
				standardId: desiredScope.StandardId,
				divisionId: desiredScope.DivisionId,
				description: DerivedScopeDescription));
			changedUserIds.Add(desiredScope.UserId);
		}

		if (assignmentsToInsert.Count > 0)
		{
			await userScopeRepository.InsertManyAsync(assignmentsToInsert, autoSave: false);
		}
		logger.LogInformation(
			"[AcademicPermissionUserScopeSyncer] Inserted derived scopes. Count={InsertedScopeCount}",
			assignmentsToInsert.Count);

		foreach (var userId in changedUserIds)
		{
			await userScopeService.InvalidateUserScopeCacheAsync(userId);
		}

		return assignmentsToInsert.Count;
	}

	private async Task DeactivateObsoleteDerivedScopesAsync(
		IEnumerable<UserScopeAssignment> existingScopes,
		IReadOnlySet<ScopeKey> desiredScopes,
		ISet<Guid> changedUserIds)
	{
		var obsoleteScopes = existingScopes
			.Where(x =>
				x.IsActive &&
				!x.IsDeleted &&
				x.UserId.HasValue &&
				IsDerivedScope(x) &&
				!desiredScopes.Contains(ScopeKey.FromAssignment(x)))
			.ToList();

		foreach (var scope in obsoleteScopes)
		{
			scope.Deactivate();
			await userScopeRepository.UpdateAsync(scope, autoSave: false);
			changedUserIds.Add(scope.UserId!.Value);
		}

		logger.LogInformation(
			"[AcademicPermissionUserScopeSyncer] Deactivated obsolete derived scopes. Count={DeactivatedScopeCount}",
			obsoleteScopes.Count);
	}

	public static bool IsDerivedScope(UserScopeAssignment assignment) =>
		IsDerivedDescription(assignment.Description);

	public static bool IsDerivedDescription(string? description) =>
		string.Equals(description, DerivedScopeDescription, StringComparison.Ordinal) ||
		string.Equals(description, LegacyAcademicPermissionScopeDescription, StringComparison.Ordinal);

	private async Task<HashSet<ScopeKey>> BuildDesiredScopesAsync()
	{
		var scopes = new HashSet<ScopeKey>();

		var academicYearPermissions = await academicYearPermissionRepository.GetListAsync();
		logger.LogInformation(
			"[AcademicPermissionUserScopeSyncer] Loaded academic year permissions. Count={PermissionCount}",
			academicYearPermissions.Count);
		foreach (var permission in academicYearPermissions)
		{
			if (permission.UserId.HasValue)
			{
				scopes.Add(new ScopeKey(permission.UserId.Value, permission.AcademicYearId));
			}
		}

		// Read hierarchy keys without materializing the AutoInclude collection graph.
		// The year scalar preserves the required parent's filtered visibility from the old board query.
		var boards = (await AsyncExecuter.ToListAsync((await educationBoardRepository.GetQueryableAsync())
			.Select(x => new { x.Id, x.AcademicYearId, AcademicYearTenantId = x.AcademicYear.TenantId })))
			.ToDictionary(x => x.Id);
		var boardPermissions = await educationBoardPermissionRepository.GetListAsync();
		logger.LogInformation(
			"[AcademicPermissionUserScopeSyncer] Loaded board permissions. Count={PermissionCount}",
			boardPermissions.Count);
		foreach (var permission in boardPermissions)
		{
			if (permission.UserId.HasValue && boards.TryGetValue(permission.EducationBoardId, out var board))
			{
				scopes.Add(new ScopeKey(permission.UserId.Value, board.AcademicYearId, board.Id));
			}
		}

		var mediums = (await AsyncExecuter.ToListAsync((await educationMediumRepository.GetQueryableAsync())
			.Select(x => new { x.Id, x.EducationBoardId }))).ToDictionary(x => x.Id);
		var mediumPermissions = await educationMediumPermissionRepository.GetListAsync();
		logger.LogInformation(
			"[AcademicPermissionUserScopeSyncer] Loaded medium permissions. Count={PermissionCount}",
			mediumPermissions.Count);
		foreach (var permission in mediumPermissions)
		{
			if (permission.UserId.HasValue &&
			    mediums.TryGetValue(permission.EducationMediumId, out var medium) &&
			    boards.TryGetValue(medium.EducationBoardId, out var board))
			{
				scopes.Add(new ScopeKey(permission.UserId.Value, board.AcademicYearId, board.Id, medium.Id));
			}
		}

		var stages = (await AsyncExecuter.ToListAsync((await educationMediumStageRepository.GetQueryableAsync())
			.Select(x => new { x.Id, x.EducationMediumId }))).ToDictionary(x => x.Id);
		var stagePermissions = await educationMediumStagePermissionRepository.GetListAsync();
		logger.LogInformation(
			"[AcademicPermissionUserScopeSyncer] Loaded stage permissions. Count={PermissionCount}",
			stagePermissions.Count);
		foreach (var permission in stagePermissions)
		{
			if (permission.UserId.HasValue &&
			    stages.TryGetValue(permission.EducationMediumStageId, out var stage) &&
			    mediums.TryGetValue(stage.EducationMediumId, out var medium) &&
			    boards.TryGetValue(medium.EducationBoardId, out var board))
			{
				scopes.Add(new ScopeKey(permission.UserId.Value, board.AcademicYearId, board.Id, medium.Id, stage.Id));
			}
		}

		var classTeacherAssignments = await classTeacherRepository.GetListAsync(
			assignment => assignment.Status == ClassTeacherAssignmentStatus.Active
		);
		var classTeacherEmployeeIds = classTeacherAssignments
			.Select(x => x.TeacherId)
			.Distinct()
			.ToList();
		var employeesById = classTeacherEmployeeIds.Count == 0
			? new Dictionary<Guid, Employee>()
			: (await employeeRepository.GetListAsync(x => classTeacherEmployeeIds.Contains(x.Id)))
				.ToDictionary(x => x.Id);

		var standardPermissions = await standardPermissionRepository.GetListAsync();
		logger.LogInformation(
			"[AcademicPermissionUserScopeSyncer] Loaded standard permissions. Count={PermissionCount}",
			standardPermissions.Count);
		var divisionPermissions = await divisionPermissionRepository.GetListAsync();
		logger.LogInformation(
			"[AcademicPermissionUserScopeSyncer] Loaded division permissions. Count={PermissionCount}",
			divisionPermissions.Count);
		var standards = standardPermissions.Count == 0 && divisionPermissions.Count == 0 && classTeacherAssignments.Count == 0
			? new Dictionary<Guid, StandardScopeRead>()
			: (await AsyncExecuter.ToListAsync((await standardRepository.GetQueryableAsync())
				.Select(x => new StandardScopeRead(x.Id, x.EducationMediumStageId)))).ToDictionary(x => x.Id);
		foreach (var permission in standardPermissions)
		{
			if (permission.UserId.HasValue &&
			    standards.TryGetValue(permission.StandardId, out var standard) &&
			    stages.TryGetValue(standard.EducationMediumStageId, out var stage) &&
			    mediums.TryGetValue(stage.EducationMediumId, out var medium) &&
			    boards.TryGetValue(medium.EducationBoardId, out var board))
			{
				scopes.Add(new ScopeKey(permission.UserId.Value, board.AcademicYearId, board.Id, medium.Id, stage.Id, standard.Id));
			}
		}

		var divisions = divisionPermissions.Count == 0
			? new Dictionary<Guid, DivisionScopeRead>()
			: (await AsyncExecuter.ToListAsync((await divisionRepository.GetQueryableAsync())
				.Select(x => new DivisionScopeRead(x.Id, x.StandardId)))).ToDictionary(x => x.Id);
		foreach (var permission in divisionPermissions)
		{
			if (permission.UserId.HasValue &&
			    divisions.TryGetValue(permission.DivisionId, out var division) &&
			    standards.TryGetValue(division.StandardId, out var standard) &&
			    stages.TryGetValue(standard.EducationMediumStageId, out var stage) &&
			    mediums.TryGetValue(stage.EducationMediumId, out var medium) &&
			    boards.TryGetValue(medium.EducationBoardId, out var board))
			{
				scopes.Add(new ScopeKey(permission.UserId.Value, board.AcademicYearId, board.Id, medium.Id, stage.Id, standard.Id, division.Id));
			}
		}

		foreach (var assignment in classTeacherAssignments)
		{
			if (!employeesById.TryGetValue(assignment.TeacherId, out var employee) ||
				!employee.UserId.HasValue ||
				!standards.TryGetValue(assignment.StandardId, out var standard) ||
				!stages.TryGetValue(standard.EducationMediumStageId, out var stage) ||
				!mediums.TryGetValue(stage.EducationMediumId, out var medium) ||
				!boards.TryGetValue(medium.EducationBoardId, out var board))
			{
				continue;
			}

			scopes.Add(new ScopeKey(
				employee.UserId.Value,
				board.AcademicYearId,
				board.Id,
				medium.Id,
				stage.Id,
				standard.Id,
				assignment.DivisionId));
		}

		return scopes;
	}

	private sealed record StandardScopeRead(Guid Id, Guid EducationMediumStageId);
	private sealed record DivisionScopeRead(Guid Id, Guid StandardId);

	private sealed record ScopeKey(
		Guid UserId,
		Guid? AcademicYearId = null,
		Guid? EducationBoardId = null,
		Guid? EducationMediumId = null,
		Guid? EducationMediumStageId = null,
		Guid? StandardId = null,
		Guid? DivisionId = null)
	{
		public static ScopeKey FromAssignment(UserScopeAssignment assignment) =>
			new(
				assignment.UserId!.Value,
				assignment.AcademicYearId,
				assignment.EducationBoardId,
				assignment.EducationMediumId,
				assignment.EducationMediumStageId,
				assignment.StandardId,
				assignment.DivisionId);
	}
}
