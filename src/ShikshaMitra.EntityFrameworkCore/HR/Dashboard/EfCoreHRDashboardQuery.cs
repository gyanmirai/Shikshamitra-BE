using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Employees.Onboarding;
using ShikshaMitra.HR.Policies;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Dashboard;

public sealed class EfCoreHRDashboardQuery(IDbContextProvider<ShikshaMitraDbContext> contexts, ICurrentTenant tenant)
	: IHRDashboardQuery, ITransientDependency
{
	public Task<IQueryable<PayrollPolicy>> GetPayrollPoliciesAsync() => SchoolQueryAsync<PayrollPolicy>();
	public Task<IQueryable<WorkCalendarPolicy>> GetWorkCalendarsAsync() => SchoolQueryAsync<WorkCalendarPolicy>();
	public async Task<IQueryable<EmployeeApplicationStatus>> GetApplicationStatusesAsync() =>
		(await SchoolQueryAsync<EmployeeApplication>()).Select(row => row.Status);

	private async Task<IQueryable<TEntity>> SchoolQueryAsync<TEntity>() where TEntity : class, IMultiTenant
	{
		var school = tenant.Id;
		var db = await contexts.GetDbContextAsync();
		return db.Set<TEntity>().AsNoTracking().Where(row => row.TenantId == school);
	}
}
