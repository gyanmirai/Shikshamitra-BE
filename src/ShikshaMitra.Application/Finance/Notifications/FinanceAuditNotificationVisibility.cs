using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Notifications;

public sealed class FinanceAuditNotificationVisibility(IRepository<FinanceAuditEvent, Guid> audits,
	IPermissionChecker permissions, IUserScopeAccessService userScopes, FinanceScopeAccessService financeScopes)
	: ITransientDependency
{
	internal async Task<string[]> ReadableKeysAsync(bool? staffOnly)
	{
		var allowed = new List<string>();
		foreach (var group in FinanceAuditNotificationEvents.All.Where(item => staffOnly == null || item.StaffOnly == staffOnly)
			.GroupBy(item => item.ViewPermission))
			if (await permissions.IsGrantedAsync(group.Key)) allowed.AddRange(group.Select(item => item.Key));
		return allowed.ToArray();
	}

	internal async Task<IQueryable<Guid>> VisibleForStaffAsync(Guid tenantId, Guid? year = null)
	{
		var scope = await userScopes.GetCurrentUserScopeAsync();
		var records = (await audits.GetQueryableAsync()).Where(row => row.TenantId == tenantId && row.AcademicYearId.HasValue);
		if (scope.TenantId != tenantId || !scope.HasAnyAccess) return records.Where(_ => false).Select(row => row.Id);
		if (year.HasValue) records = records.Where(row => row.AcademicYearId == year);
		if (scope.HasTenantWideScope()) return records.Select(row => row.Id);
		var fullYears = scope.WildcardBoardAcademicYearIds.ToArray();
		var years = scope.AcademicYearIds.ToArray();
		var students = await financeScopes.GetScopedStudentIdsQueryAsync();
		return records.Where(row => Enumerable.Contains(fullYears, row.AcademicYearId!.Value) ||
			(Enumerable.Contains(years, row.AcademicYearId!.Value) && row.StudentId.HasValue &&
				students.Contains(row.StudentId.Value))).Select(row => row.Id);
	}

	internal async Task<IQueryable<Guid>> VisibleForGuardiansAsync(Guid tenantId, IQueryable<Guid> guardianStudents) =>
		(await audits.GetQueryableAsync()).Where(row => row.TenantId == tenantId && row.AcademicYearId.HasValue &&
			row.StudentId.HasValue && guardianStudents.Contains(row.StudentId.Value)).Select(row => row.Id);
}
