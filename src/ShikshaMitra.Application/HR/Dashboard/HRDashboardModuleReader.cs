using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Onboarding;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Dashboard;

public class HRDashboardModuleReader(
	HrEmployeeScopeQueryService employeeScope,
	IRepository<EmployeeApplication, Guid> applicationRepository,
	IAsyncQueryableExecuter executer) : ITransientDependency
{
	internal async Task<List<DashboardEmployee>> ReadEmployeesAsync(UserScopeContext scope) =>
		await executer.ToListAsync((await employeeScope.BuildScopedEmployeeQueryAsync(scope)).Select(DashboardEmployee.Projection));

	internal static HRDashboardOperationalWorkforceDto CountWorkforce(List<DashboardEmployee> employees, DateOnly today)
	{
		var active = employees.Where(x => x.IsEligible(today, today)).ToList();
		var teaching = active.Count(x => x.EmployeeGroup == EmployeeGroupType.Teaching);
		var monthStart = new DateOnly(today.Year, today.Month, 1);
		return new(active.Count, teaching, active.Count - teaching,
			active.Count(x => x.DateOfJoining.HasValue && x.DateOfJoining.Value >= monthStart && x.DateOfJoining.Value <= today));
	}

	internal async Task<HRDashboardOnboardingDto> ReadOnboardingAsync()
	{
		var query = await applicationRepository.GetQueryableAsync();
		var groups = await executer.ToListAsync(query.GroupBy(x => x.Status)
			.Select(x => new { Status = x.Key, Count = x.Count() }));
		return new(
			groups.Where(x => x.Status == EmployeeApplicationStatus.ReadyForOnboarding).Sum(x => x.Count),
			groups.Where(x => x.Status is EmployeeApplicationStatus.Applied or EmployeeApplicationStatus.Screening or
				EmployeeApplicationStatus.Interviewing or EmployeeApplicationStatus.Offered).Sum(x => x.Count));
	}
}
