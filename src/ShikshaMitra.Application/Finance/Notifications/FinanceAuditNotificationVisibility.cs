using System;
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
	IPermissionChecker permissions, Lazy<IUserScopeAccessService> userScopes, Lazy<FinanceScopeAccessService> financeScopes)
	: ITransientDependency
{
	internal async Task<string[]> ReadableKeysAsync(bool? staffOnly)
	{
		var events = FinanceAuditNotificationEvents.All.Where(item => staffOnly == null || item.StaffOnly == staffOnly).ToArray();
		var names = events.Select(item => item.ViewPermission).Distinct(StringComparer.Ordinal).ToArray();
		if (names.Length == 0) return [];
		var grants = (await permissions.IsGrantedAsync(names)).Result;
		return events.Where(item => grants.TryGetValue(item.ViewPermission, out var result) && result == PermissionGrantResult.Granted)
			.Select(item => item.Key).ToArray();
	}

	internal async Task<IQueryable<Guid>> VisibleForStaffAsync(Guid tenantId, Guid? year = null, NotificationUnreadQueries? badge = null)
	{
		var scope = await userScopes.Value.GetCurrentUserScopeAsync();
		var records = (badge?.Audits ?? await audits.GetQueryableAsync()).Where(row => row.TenantId == tenantId && row.AcademicYearId.HasValue);
		if (scope.TenantId != tenantId || !scope.HasAnyAccess) return records.Where(_ => false).Select(row => row.Id);
		if (year.HasValue) records = records.Where(row => row.AcademicYearId == year);
		if (scope.HasTenantWideScope()) return records.Select(row => row.Id);
		var fullYears = scope.WildcardBoardAcademicYearIds.ToArray();
		var years = scope.AcademicYearIds.ToArray();
		var students = (await financeScopes.Value.GetScopedStudentsQueryAsync(badge?.Students)).Select(student => student.Id);
		return records.Where(row => Enumerable.Contains(fullYears, row.AcademicYearId!.Value) ||
			(Enumerable.Contains(years, row.AcademicYearId!.Value) && row.StudentId.HasValue &&
				students.Contains(row.StudentId.Value))).Select(row => row.Id);
	}

	internal async Task<IQueryable<Guid>> VisibleForGuardiansAsync(Guid tenantId, IQueryable<Guid> guardianStudents,
		NotificationUnreadQueries? badge = null) =>
		(badge?.Audits ?? await audits.GetQueryableAsync()).Where(row => row.TenantId == tenantId && row.AcademicYearId.HasValue &&
			row.StudentId.HasValue && guardianStudents.Contains(row.StudentId.Value)).Select(row => row.Id);
}
