using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using ShikshaMitra.HR.Employees.ReportingManagerInfo;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Employees;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class ReportingManagerApi_Tests : ShikshaMitraApiTestBase
{
	private const string BaseUrl = "/api/employees";

	public ReportingManagerApi_Tests(ShikshaMitraApiTestFactory factory) : base(factory) { }

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Reporting_access_uses_the_committed_hierarchy_on_the_next_request()
	{
		var manager = await EmployeeTestHelper.CreateEmployeeAsync(Client, "OriginalManager");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, manager.Id);
		var replacement = await CreateActiveManagerAsync("NewManager");
		var employee = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "MovingReport");
		await AssignManagerAsync(employee, manager.Id);
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var currentTenant = services.GetRequiredService<ICurrentTenant>();
		using var tenant = currentTenant.Change(Guid.Parse(TestAuthHandler.TestTenantId));
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		var access = services.GetRequiredService<IReportingManagerAccessService>();
		var actor = manager.UserId!.Value;
		using (var read = units.Begin(requiresNew: true))
		{
			(await access.HasReporteesAsync(actor)).ShouldBeTrue();
			using (currentTenant.Change(Guid.NewGuid()))
				(await access.HasReporteesAsync(actor)).ShouldBeFalse();
			(await access.GetReporteeEmployeeIdsAsync(actor)).ShouldContain(employee);
			await read.CompleteAsync();
		}
		// Exercise the shared employee persistence path independently of the HTTP cache hook.
		using (var write = units.Begin(requiresNew: true))
		{
			var staff = services.GetRequiredService<IEmployeeRepository>();
			var row = await staff.GetAsync(employee);
			row.AssignReportingManager(replacement);
			await staff.UpdateAsync(row, autoSave: true);
			await write.CompleteAsync();
		}
		using var next = units.Begin(requiresNew: true);
		(await access.HasReporteesAsync(actor)).ShouldBeFalse();
		(await access.GetReporteeEmployeeIdsAsync(actor)).ShouldNotContain(employee);
		await next.CompleteAsync();
	}

	#region Tier 0 — Critical

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Get_Reporting_Manager()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "RMGet");
		var url = $"{BaseUrl}/{empId}/reporting-manager";
		var unassigned = await Client.GetFromJsonAsync<ReportingManagerResponse>(url, JsonOptions);
		unassigned!.EmployeeId.ShouldBe(empId);
		unassigned.ReportingManager.ShouldBeNull();

		var managerId = await CreateActiveManagerAsync("RMRead");
		await AssignManagerAsync(empId, managerId);
		using var response = await Client.GetAsync(url);
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var assigned = await response.Content.ReadFromJsonAsync<ReportingManagerResponse>(JsonOptions);
		assigned!.ReportingManager!.Id.ShouldBe(managerId);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Assign_Reporting_Manager()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "RMAssignee");
		var managerId = await CreateActiveManagerAsync("RMManager");
		await AssignManagerAsync(empId, managerId);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Forbid_Non_Hr_User_From_Assigning_Reporting_Manager()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "RMAuthAssignee");
		var managerId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "RMAuthManager");
		using var nonHrClient = Factory.CreateClient();
		nonHrClient.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, Guid.NewGuid().ToString());
		nonHrClient.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Teacher");

		var response = await nonHrClient.PutAsJsonAsync(
			$"{BaseUrl}/{empId}/reporting-manager",
			new ReportingManagerRequest { ReportingManagerId = managerId.ToString() },
			JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	#endregion

	#region Tier 1 — Important

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_Error_For_Nonexistent_Employee()
	{
		var response = await Client.GetAsync($"{BaseUrl}/{Guid.NewGuid()}/reporting-manager");

		response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Employees_Under_Manager()
	{
		var manager = await EmployeeTestHelper.CreateEmployeeAsync(Client, "RMManagerList");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, manager.Id);
		var managerId = manager.Id;
		using var caller = CreateClientAs(manager.UserId!.Value);
		var reportId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "RMReport");
		await AssignManagerAsync(reportId, managerId);
		await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "RMUnassigned");
		using var response = await caller.GetAsync($"{BaseUrl}/reporting-manager/{managerId}/employees");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var reports = await response.Content.ReadFromJsonAsync<EmployeesUnderManagerResponse>(JsonOptions);
		reports!.Employees.ShouldHaveSingleItem().Id.ShouldBe(reportId);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("00000000-0000-0000-0000-000000000000")]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_BadRequest_When_Assigning_Empty_Reporting_Manager(string? reportingManagerId)
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "RMEmpty");

		var response = await Client.PutAsJsonAsync(
			$"{BaseUrl}/{empId}/reporting-manager",
			new { reportingManagerId },
			JsonOptions);
		var rawPayload = await response.Content.ReadAsStringAsync();

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, rawPayload);
		rawPayload.ShouldContain("Reporting manager is required");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_BadRequest_When_Assigning_Without_Reporting_Manager_Field()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "RMMissing");

		var response = await Client.PutAsJsonAsync(
			$"{BaseUrl}/{empId}/reporting-manager",
			new { },
			JsonOptions);
		var rawPayload = await response.Content.ReadAsStringAsync();

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, rawPayload);
		rawPayload.ShouldContain("Reporting manager is required");
	}

	#endregion

	#region Tier 2 — Extended

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Assign_Then_Verify_Reporting_Manager()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "RMVerifyEmp");
		var managerId = await CreateActiveManagerAsync("RMVerifyMgr");
		await AssignManagerAsync(empId, managerId);

		var getResponse = await Client.GetAsync($"{BaseUrl}/{empId}/reporting-manager");
		getResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await getResponse.Content.ReadFromJsonAsync<ReportingManagerResponse>(JsonOptions);
		body.ShouldNotBeNull();
		body.EmployeeId.ShouldBe(empId);
		body.ReportingManager.ShouldNotBeNull();
		body.ReportingManager.Id.ShouldBe(managerId);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Reassign_Manager_From_A_To_B()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "RMReassignE");
		var managerA = await CreateActiveManagerAsync("RMReassignA");
		var managerB = await CreateActiveManagerAsync("RMReassignB");

		await AssignManagerAsync(empId, managerA);
		await AssignManagerAsync(empId, managerB);

		var getResponse = await Client.GetAsync($"{BaseUrl}/{empId}/reporting-manager");
		getResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await getResponse.Content.ReadFromJsonAsync<ReportingManagerResponse>(JsonOptions);
		body.ShouldNotBeNull();
		body.ReportingManager.ShouldNotBeNull();
		body.ReportingManager.Id.ShouldBe(managerB);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Return_Correct_Count_Of_Employees_Under_Manager()
	{
		var manager = await EmployeeTestHelper.CreateEmployeeAsync(Client, "RMCountMgr");
		var managerId = manager.Id;
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, managerId);
		var emp1 = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "RMCountE1");
		var emp2 = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "RMCountE2");

		await AssignManagerAsync(emp1, managerId);
		await AssignManagerAsync(emp2, managerId);

		var route = $"{BaseUrl}/reporting-manager/{managerId}/employees";
		using var unlinked = CreateClientAs(Guid.NewGuid());
		unlinked.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "admin");
		(await unlinked.GetAsync(route)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await unlinked.GetAsync($"{BaseUrl}/reporting-manager/my/employees")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var caller = CreateClientAs(manager.UserId!.Value);
		caller.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Teacher");
		(await caller.GetAsync($"{BaseUrl}/reporting-manager/{emp1}/employees")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var response = await caller.GetAsync(route);
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<EmployeesUnderManagerResponse>(JsonOptions);
		body.ShouldNotBeNull();
		body.Employees.Select(employee => employee.Id).OrderBy(id => id)
			.ShouldBe(new[] { emp1, emp2 }.OrderBy(id => id));
	}

	#endregion

	private async Task<Guid> CreateActiveManagerAsync(string fixtureName)
	{
		var id = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, fixtureName);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, id);
		return id;
	}

	private async Task AssignManagerAsync(Guid employeeId, Guid managerId)
	{
		using var response = await Client.PutAsJsonAsync(
			$"{BaseUrl}/{employeeId}/reporting-manager",
			new ReportingManagerRequest { ReportingManagerId = managerId.ToString() },
			JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
	}
}
