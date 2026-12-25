using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ShikshaMitra.Controllers.HR.Employees;
using ShikshaMitra.HR.Employees.Dashboard;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Employees.Search;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Users;
using Xunit;

namespace ShikshaMitra.HR.Employees;

public class EmployeeDirectoryActivation_Tests
{
	[Fact]
	public async Task Lists_and_options_require_only_the_search_service()
	{
		var search = Substitute.For<IEmployeeSearchAppService>();
		var list = new EmployeeListResponse();
		var options = new EmployeeOptionsResponse();
		search.GetFilteredListAsync(Arg.Any<GetEmployeeListInput>()).Returns(list);
		search.GetOptionsAsync(Arg.Any<GetEmployeeListInput>()).Returns(options);
		using var services = new ServiceCollection().AddSingleton(search).BuildServiceProvider();
		var controller = new EmployeesController { LazyServiceProvider = new AbpLazyServiceProvider(services) };

		Assert.Same(list, await controller.GetAllEmployeesAsync());
		Assert.Same(options, await controller.GetEmployeeOptionsAsync());
	}

	[Fact]
	public async Task Dashboard_requires_only_the_dashboard_service_and_keeps_the_requested_date()
	{
		var dashboard = Substitute.For<IEmployeeDashboardAppService>();
		var employeeId = Guid.NewGuid();
		var date = new DateTime(2026, 12, 15);
		var result = new EmployeeDashboardDto();
		dashboard.GetAsync(employeeId, date).Returns(result);
		using var services = new ServiceCollection().AddSingleton(dashboard).BuildServiceProvider();
		var controller = new EmployeesController { LazyServiceProvider = new AbpLazyServiceProvider(services) };

		Assert.Same(result, await controller.GetEmployeeDashboardAsync(employeeId, date));
	}

	[Fact]
	public async Task Profile_by_id_requires_only_the_requested_employee_service()
	{
		var profile = Substitute.For<IEmployeeProfileAppService>();
		var employeeId = Guid.NewGuid();
		var result = new EmployeeDetails { Id = employeeId };
		profile.GetAsync(employeeId).Returns(result);
		using var services = new ServiceCollection().AddSingleton(profile).BuildServiceProvider();
		var controller = new EmployeesController { LazyServiceProvider = new AbpLazyServiceProvider(services) };

		Assert.Same(result, await controller.GetEmployeeByIdAsync(employeeId));
	}

	[Fact]
	public async Task My_profile_uses_the_current_employee_service_without_directory_access()
	{
		var user = Substitute.For<ICurrentUser>();
		user.Id.Returns(Guid.NewGuid());
		var current = Substitute.For<ICurrentEmployeeProfileAppService>();
		var employee = new EmployeeDto { Id = Guid.NewGuid(), UserId = user.Id };
		current.GetCurrentAsync().Returns(employee);
		using var services = new ServiceCollection().AddSingleton(user).AddSingleton(current).BuildServiceProvider();
		var controller = new EmployeesController { LazyServiceProvider = new AbpLazyServiceProvider(services) };

		var details = await controller.GetCurrentEmployeeAsync();
		Assert.Equal(employee.Id, details.Id);
		Assert.Equal(user.Id, details.UserId);
	}
}
