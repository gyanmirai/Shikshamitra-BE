using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Finance;

internal static class FinanceReviewerTestHelper
{
	/// <summary>
	/// Makes an existing user the reporting manager of the default test user, who raises the requests.
	/// </summary>
	public static async Task AssignDefaultRequesterAsync(IServiceProvider rootServices, Guid reviewerId)
	{
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var scope = rootServices.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(new AbpUnitOfWorkOptions(), requiresNew: true);
		var role = new IdentityRole(Guid.NewGuid(), $"finance-reviewer-{reviewerId:N}", tenantId);
		role.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
		role.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
		await services.GetRequiredService<IRepository<IdentityRole, Guid>>().InsertAsync(role, autoSave: true);

		var employees = services.GetRequiredService<IEmployeeRepository>();
		var manager = services.GetRequiredService<EmployeeManager>();
		async Task<Employee> GetOrAddEmployeeAsync(Guid userId)
		{
			if (await employees.GetEmployeeByUserIdAsync(userId) is { } existing) return existing;
			var key = Guid.NewGuid().ToString("N");
			var employee = await manager.CreateEmployeeAsync(userId, role.Id,
				"Finance", "Staff", null, "Finance Staff", EmployeeStatusType.Active, null,
				panNo: key[..10].ToUpperInvariant(), adharNo: key[10..22],
				employeeGroup: EmployeeGroupType.NonTeaching);
			return await employees.InsertAsync(employee, autoSave: true);
		}

		var reviewer = await GetOrAddEmployeeAsync(reviewerId);
		var requester = await GetOrAddEmployeeAsync(Guid.Parse(TestAuthHandler.TestUserId));
		requester.AssignReportingManager(reviewer.Id);
		await employees.UpdateAsync(requester);
		await uow.CompleteAsync();
	}
}
