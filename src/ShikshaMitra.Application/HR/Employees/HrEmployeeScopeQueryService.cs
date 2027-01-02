using ShikshaMitra.Security.UserScope;
using ShikshaMitra.HR;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Employees;

[RemoteService(false)]
public class HrEmployeeScopeQueryService(
	Lazy<IRepository<EmployeeOrganizationAssignment, Guid>> employeeOrganizationAssignmentRepository,
	Lazy<IEmployeeAttendanceRepository> employeeAttendanceRepository,
	HrUserScopeAccessService hrScopeAccessService,
	HrMediumStageScopeReader stageScopeReader,
	Lazy<HrEmployeeScopedQueryBuilder> scopedQueryBuilder)
	: ApplicationService, ITransientDependency
{
	public async Task<List<Guid>> GetAccessibleStageIdsAsync(UserScopeContext scope)
	{
		return await hrScopeAccessService.ResolveAccessibleStageIdsAsync(scope);
	}

	public async Task<bool> HasOrganizationAssignmentHistoryAsync(Guid employeeId)
	{
		var tenantId = CurrentTenant.Id;
		// Removing an assignment must not reopen completed onboarding as a creator-owned draft.
		using (DataFilter.Disable<ISoftDelete>())
		{
			return await employeeOrganizationAssignmentRepository.Value.AnyAsync(x =>
				x.TenantId == tenantId && x.EmployeeId == employeeId);
		}
	}

	public void EnsureHasConcreteHrAccess(UserScopeContext scope, string operation)
	{
		hrScopeAccessService.EnsureHasConcreteHrAccess(scope, operation);
	}

	public async Task<IQueryable<Employee>> BuildScopedEmployeeQueryAsync(
		UserScopeContext scope,
		HrEmployeeScopeOptions? options = null)
		=> await scopedQueryBuilder.Value.BuildAsync(scope, options);

	public async Task<Dictionary<Guid, List<Guid>>> BuildEmployeeStageLookupAsync(
		IEnumerable<Guid> employeeIds,
		Guid? academicYearId = null)
	{
		var ids = employeeIds.Distinct().ToList();
		if (ids.Count == 0)
		{
			return new Dictionary<Guid, List<Guid>>();
		}

		var rows = await AsyncExecuter.ToListAsync(StageRows(
			await employeeOrganizationAssignmentRepository.Value.GetQueryableAsync(), ids));

		if (academicYearId.HasValue)
		{
			var stageIds = rows.Select(x => x.EducationMediumStageId).Distinct().ToList();
			var stageScopes = await stageScopeReader.GetByStageIdsAsync(stageIds);
			rows = rows
				.Where(x =>
					stageScopes.TryGetValue(x.EducationMediumStageId, out var stageScope) &&
					stageScope.AcademicYearId == academicYearId.Value)
				.ToList();
		}

		return ToStageLookup(rows);
	}

	internal static Dictionary<Guid, List<Guid>> ToStageLookup(IEnumerable<StageRow> rows) =>
		rows.GroupBy(x => x.EmployeeId)
			.ToDictionary(
				x => x.Key,
				x => x.Select(y => y.EducationMediumStageId).Distinct().ToList());

	internal sealed record StageRow(Guid EmployeeId, Guid EducationMediumStageId);

	internal static IQueryable<StageRow> StageRows(IQueryable<EmployeeOrganizationAssignment> query, List<Guid> ids) =>
		query.Where(x => ids.Contains(x.EmployeeId)).Select(x => new StageRow(x.EmployeeId, x.EducationMediumStageId));

	public async Task<IQueryable<EmployeeAttendance>> BuildScopedAttendanceQueryAsync(
		UserScopeContext scope,
		Guid? educationMediumStageId = null)
	{
		var attendanceQuery = await employeeAttendanceRepository.Value.GetQueryableAsync();
		return await ApplyScopedAttendanceFilterAsync(attendanceQuery, scope, educationMediumStageId);
	}

	public async Task<IQueryable<EmployeeAttendance>> ApplyScopedAttendanceFilterAsync(
		IQueryable<EmployeeAttendance> attendanceQuery,
		UserScopeContext scope,
		Guid? educationMediumStageId = null)
	{
		if (educationMediumStageId.HasValue)
		{
			await EnsureStageInScopeAsync(scope, educationMediumStageId.Value);
			return attendanceQuery.Where(x => x.EducationMediumStageId == educationMediumStageId.Value);
		}

		if (HrUserScopeAccess.HasHrWideAccess(scope))
		{
			return attendanceQuery;
		}

		var accessibleStageIds = await hrScopeAccessService.ResolveAccessibleStageIdsAsync(scope);
		return attendanceQuery.Where(x =>
			x.EducationMediumStageId.HasValue &&
			accessibleStageIds.Contains(x.EducationMediumStageId.Value));
	}

	public Guid? ResolveDisplayStage(
		IReadOnlyCollection<Guid> employeeStageIds,
		UserScopeContext scope,
		Guid? educationMediumStageId = null)
	{
		if (educationMediumStageId.HasValue)
		{
			return educationMediumStageId.Value;
		}

		if (employeeStageIds.Count == 0)
		{
			return null;
		}

		if (HrUserScopeAccess.HasHrWideAccess(scope))
		{
			return employeeStageIds.First();
		}

		var scopedStage = employeeStageIds.FirstOrDefault(stageId => scope.CanAccessMediumStage(stageId));
		return scopedStage == Guid.Empty ? null : scopedStage;
	}

	public async Task<Guid?> ResolveDisplayStageAsync(
		IReadOnlyCollection<Guid> employeeStageIds,
		UserScopeContext scope,
		Guid? educationMediumStageId = null)
	{
		if (educationMediumStageId.HasValue)
		{
			return educationMediumStageId.Value;
		}

		if (employeeStageIds.Count == 0)
		{
			return null;
		}

		if (HrUserScopeAccess.HasHrWideAccess(scope))
		{
			return employeeStageIds.First();
		}

		var accessible = await ResolveAccessibleDisplayStagesAsync(employeeStageIds, scope);
		return employeeStageIds.Where(accessible.Contains).Select(stageId => (Guid?)stageId).FirstOrDefault();
	}

	internal async Task<HashSet<Guid>> ResolveAccessibleDisplayStagesAsync(
		IReadOnlyCollection<Guid> stageIds, UserScopeContext scope)
	{
		if (HrUserScopeAccess.HasHrWideAccess(scope))
			return stageIds.ToHashSet();

		var stageScopes = await stageScopeReader.GetByStageIdsAsync(stageIds);
		return stageIds.Where(stageId =>
		{
			stageScopes.TryGetValue(stageId, out var parentScope);
			return scope.CanAccessMediumStage(
				stageId,
				parentScope?.MediumId,
				parentScope?.BoardId,
				parentScope?.AcademicYearId);
		}).ToHashSet();
	}

	private async Task EnsureStageInScopeAsync(UserScopeContext scope, Guid educationMediumStageId)
	{
		if (await hrScopeAccessService.CanAccessEmployeeStageAsync(scope, educationMediumStageId))
		{
			return;
		}

		throw new BusinessException(HRErrorCodes.TakeAttendanceMediumStageOutOfScope);
	}
}

public class HrEmployeeScopeOptions
{
	public Guid? AcademicYearId { get; set; }
	public Guid? EducationMediumStageId { get; set; }
	public DateOnly? ActiveOnOrAfter { get; set; }
	public DateOnly? JoinedOnOrBefore { get; set; }
	public bool TreatNullStatusAsActive { get; set; } = true;
	public bool IncludeUnassignedEmployeesWhenAcademicYearScoped { get; set; }
}
