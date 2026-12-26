using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Threading;

namespace ShikshaMitra.HR.Employees.Search;

[RemoteService(false)]
public class EmployeeSearchVisibilityService(
	IEmployeeRepository employees,
	IUserScopeResolutionRepository assignments,
	IUserScopeService scopes,
	ICancellationTokenProvider cancellation)
	: ApplicationService, ITransientDependency
{
	internal async Task<IQueryable<Employee>> GetDirectoryQueryAsync()
	{
		var query = await employees.GetQueryableAsync();
		// A current direct or role assignment can cover the whole school without walking the reporting tree.
		if (CurrentTenant.Id is { } school && CurrentUser.TenantId == school && CurrentUser.Id is { } actor &&
			await assignments.HasActiveTenantWideAssignmentAsync(actor, cancellation.Token))
			return query.Where(employee => employee.TenantId == school && !employee.IsDeleted);

		return await ApplyVisibilityScopeAsync(query);
	}

	public async Task<IQueryable<Employee>> ApplyVisibilityScopeAsync(IQueryable<Employee> query)
	{
		if (CurrentUser.Id is not { } userId) return query.Where(_ => false);
		var scope = await scopes.GetUserScopeAsync(userId, cancellation.Token);
		if (!HrUserScopeAccess.HasAnyConcreteHrStageAccess(scope))
			return query.Where(employee => employee.UserId == userId);
		var authorized = await LazyServiceProvider.LazyGetRequiredService<HrEmployeeScopedQueryBuilder>().BuildAsync(scope);
		return query.Where(employee => authorized.Select(item => item.Id).Contains(employee.Id));
	}
}