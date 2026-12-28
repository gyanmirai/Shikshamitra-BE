using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;

[RemoteService(false)]
public class TakeAttendanceAccessService(IUserScopeResolutionRepository assignments)
	: ApplicationService, ITransientDependency
{
	// Reuse services within this instance, never permission results across checks.
	private HrUserScopeAccessService HrScope => LazyServiceProvider.LazyGetRequiredService<HrUserScopeAccessService>();

	internal Task<bool> CanEditOwnAttendanceAsync() =>
		CurrentTenant.Id.HasValue && CurrentUser.Id is Guid actor
			? LazyServiceProvider.LazyGetRequiredService<AdminPermissionAccess>().IsAdminAsync(actor) : Task.FromResult(false);

	internal async Task EnsureIndependentImportAsync(IEnumerable<Guid> employeeIds)
	{
		if (await IncludesOperatorAsync(employeeIds))
			throw new BusinessException(HRErrorCodes.AttendanceSelfActionForbidden);
	}

	internal async Task EnsureRegisterOperatorAsync(IEnumerable<Guid> employeeIds, string? reason)
	{
		if (await IncludesOperatorAsync(employeeIds))
			await RequireSelfEditReasonAsync(reason, 500);
	}

	internal async Task<string> RequireSelfEditReasonAsync(string? reason, int maxLength)
	{
		if (!await CanEditOwnAttendanceAsync())
			throw new BusinessException(HRErrorCodes.AttendanceSelfActionForbidden);
		if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > maxLength)
			throw new BusinessException(HRErrorCodes.AttendanceSelfReasonRequired);
		return reason.Trim();
	}

	private async Task<bool> IncludesOperatorAsync(IEnumerable<Guid> employeeIds)
	{
		var ids = employeeIds.Distinct().ToArray();
		return await AsyncExecuter.AnyAsync((await OperatorEmployeeIdsAsync()).Where(id => Enumerable.Contains(ids, id)));
	}

	internal async Task<IQueryable<Guid>> OperatorEmployeeIdsAsync()
	{
		if (CurrentTenant.Id is not Guid school || CurrentUser.Id is not Guid actor)
			throw new BusinessException(HRErrorCodes.AttendanceSelfActionForbidden);
		var employees = LazyServiceProvider.LazyGetRequiredService<IEmployeeRepository>();
		return (await employees.GetQueryableAsync()).Where(e => e.TenantId == school && e.UserId == actor)
			.Select(e => e.Id);
	}

	internal async Task<bool> HasSchoolWideAccessAsync()
	{
		if (CurrentTenant.Id is not Guid school) return false;

		// A current direct or role grant is sufficient. Admins and inherited grants still use full resolution.
		if (CurrentUser.TenantId == school && CurrentUser.Id is Guid actor &&
			await assignments.HasActiveTenantWideAssignmentAsync(actor))
			return true;

		var scope = await EnsureCanOperateAttendanceAsync();
		return scope.TenantId == school && HrUserScopeAccess.HasHrWideAccess(scope);
	}

	public async Task<UserScopeContext> EnsureCanOperateAttendanceAsync()
	{
		var uid = CurrentUser.Id;
		if (!uid.HasValue)
		{
			throw new BusinessException(HRErrorCodes.AttendanceImportPreviewInvalid);
		}

		var scope = await LazyServiceProvider.LazyGetRequiredService<IUserScopeService>().GetUserScopeAsync(uid.Value);
		if (HrUserScopeAccess.HasHrWideAccess(scope))
		{
			return scope;
		}

		HrScope.EnsureHasConcreteHrAccess(scope, nameof(EnsureCanOperateAttendanceAsync));

		return scope;
	}

	public async Task EnsureEmployeeScopeAllowedAsync(UserScopeContext scope, Guid? employeeStageId)
	{
		await HrScope.EnsureCanAccessEmployeeStageAsync(
			scope,
			employeeStageId,
			nameof(EnsureEmployeeScopeAllowedAsync));
	}

	public async Task<HashSet<Guid>> ResolveAccessibleStageIdsAsync(UserScopeContext scope) =>
		HrUserScopeAccess.HasHrWideAccess(scope)
			? []
			: (await HrScope.ResolveAccessibleStageIdsAsync(scope)).ToHashSet();

	public static Guid? ResolveAssignedStageForScope(
		IReadOnlyCollection<Guid> assignedStages,
		UserScopeContext scope,
		IReadOnlySet<Guid> accessibleStageIds)
	{
		if (assignedStages.Count == 0)
		{
			return null;
		}

		if (HrUserScopeAccess.HasHrWideAccess(scope))
		{
			return assignedStages.First();
		}

		var scopedStage = assignedStages.FirstOrDefault(accessibleStageIds.Contains);
		return scopedStage == Guid.Empty ? assignedStages.First() : scopedStage;
	}

	public static void EnsureTenantWideDayLockAllowed(UserScopeContext scope)
	{
		if (HrUserScopeAccess.HasHrWideAccess(scope))
		{
			return;
		}

		throw new BusinessException(HRErrorCodes.TakeAttendanceMediumStageOutOfScope);
	}
}
