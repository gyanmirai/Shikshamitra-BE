using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.EventHandlers;
using ShikshaMitra.HR.Employees.ReportingManagerInfo;
using ShikshaMitra.HR.Employees.Status;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.Templates;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Library.Books;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Employees;

public sealed class EmployeeStatusApiTestFactory : ShikshaMitraApiTestFactory
{
	public ILogger<EmployeeStatusChangedEventHandler> StatusLogger { get; } = Substitute.For<ILogger<EmployeeStatusChangedEventHandler>>();

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.ConfigureTestServices(services => services.AddSingleton(StatusLogger));
	}
}

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public partial class EmployeeStatusApi_Tests : ShikshaMitraApiTestBase, IClassFixture<EmployeeStatusApiTestFactory>
{
	private const string BaseUrl = "/api/employees";
	private static readonly DateOnly TestEffectiveDate = EmployeeTestHelper.SchoolToday.AddDays(-1);

	public EmployeeStatusApi_Tests(EmployeeStatusApiTestFactory factory) : base(factory) { }

	#region Tier 0 — Critical

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Update_Employee_Status_To_Inactive()
	{
		var empId = await CreateActiveEmployeeAsync("StatusInactive");

		var request = new EmployeeStatusUpdateRequest
		{
			EmployeeStatusType = 1,
			Remarks = "Going on sabbatical",
			EffectiveDate = TestEffectiveDate
		};

		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/status", request, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<EmployeeStatusUpdateResponse>(JsonOptions);
		body.ShouldNotBeNull();
		body.CurrentStatus.ShouldBe(1);
		body.EffectiveDate.ShouldBe(TestEffectiveDate);

		(await ReadStatusAsync(empId))!.ChangeReason.ShouldBe(request.Remarks);
		var changes = ((EmployeeStatusApiTestFactory)Factory).StatusLogger.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(ILogger.Log))
			.Select(call => call.GetArguments()[2]!.ToString()!)
			.Where(message => message.Contains(empId.ToString()) && message.Contains("Inactive"))
			.ToList();
		changes.ShouldNotBeEmpty();
		changes.ShouldAllBe(message => !message.Contains(request.Remarks!));
	}

	private async Task<Employee?> ReadStatusAsync(Guid id)
	{
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		return await scope.ServiceProvider.GetRequiredService<IEmployeeRepository>().FindAsync(id);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Reject_Non_Active_Status_Without_Effective_Date()
	{
		var empId = await CreateActiveEmployeeAsync("StatusNoEffectiveDate");

		var response = await Client.PutAsJsonAsync(
			$"{BaseUrl}/{empId}/status",
			new EmployeeStatusUpdateRequest
			{
				EmployeeStatusType = 1,
				Remarks = "Missing effective date"
			},
			JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Reject_Future_Exit_Effective_Date()
	{
		var employeeId = await CreateActiveEmployeeAsync("StatusFutureExit");
		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{employeeId}/status", new EmployeeStatusUpdateRequest
		{
			EmployeeStatusType = 2,
			Remarks = "Future exit",
			EffectiveDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10))
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await response.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.EmployeeStatusFutureEffectiveDate);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Reject_Exit_Effective_Date_Before_Joining()
	{
		var joiningDate = EmployeeTestHelper.SchoolToday;
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "StatusExitBeforeJoining",
			dateOfJoining: joiningDate.ToDateTime(TimeOnly.MinValue));
		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{employee.Id}/status", new EmployeeStatusUpdateRequest
		{
			EmployeeStatusType = 2,
			Remarks = "Invalid pre-employment exit",
			EffectiveDate = joiningDate.AddDays(-1)
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await response.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.EmployeeStatusEffectiveDateBeforeJoining);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Block_Activating_Employee_Without_Salary_Structure()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "StatusActiveNoPayroll");
		var readiness = await Client.GetFromJsonAsync<EmployeeActivationReadinessResponse>(
			$"{BaseUrl}/{empId}/activation-readiness", JsonOptions);
		readiness.ShouldNotBeNull();
		readiness.CanActivate.ShouldBeFalse();
		readiness.BlockerCodes.ShouldContain("PAYROLL_SETUP_REQUIRED");

		var toActive = new EmployeeStatusUpdateRequest
		{
			EmployeeStatusType = 0,
			Remarks = "Try activate",
		};
		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/status", toActive, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var body = await response.Content.ReadAsStringAsync();
		body.ShouldContain("HR:Employee:010201");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Block_Activating_Left_Employee_Before_Payroll_Guard()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "StatusLeftNoReactivate");
		var toLeft = new EmployeeStatusUpdateRequest
		{
			EmployeeStatusType = 2,
			Remarks = "Employee left",
			EffectiveDate = TestEffectiveDate
		};
		(await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/status", toLeft, JsonOptions))
			.StatusCode.ShouldBe(HttpStatusCode.OK);

		var toActive = new EmployeeStatusUpdateRequest
		{
			EmployeeStatusType = 0,
			Remarks = "Try reactivate",
		};
		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/status", toActive, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var body = await response.Content.ReadAsStringAsync();
		body.ShouldContain("HR:Employee:010025");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Update_Employee_Status_With_Empty_Remarks_String()
	{
		var empId = await CreateActiveEmployeeAsync("StatusEmptyRemarks");

		var request = new EmployeeStatusUpdateRequest
		{
			EmployeeStatusType = 1,
			Remarks = string.Empty,
			EffectiveDate = TestEffectiveDate
		};

		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/status", request, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	#endregion

	#region Tier 1 — Important

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Staff_Deactivation_Check_Should_Expose_Library_Obligations_Only_To_An_Authorized_Reader()
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "StatusLibraryClearance");
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			var school = Guid.Parse(TestAuthHandler.TestTenantId);
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(school);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var issues = services.GetRequiredService<IRepository<BookIssue, Guid>>();
			var day = new DateTime(2026, 5, 8, 0, 0, 0, DateTimeKind.Utc);
			await issues.InsertAsync(new(Guid.NewGuid(), Guid.NewGuid(), "STAFF-EXIT-OPEN", employee, 1, day, day.AddDays(7), school), true);
			await unit.CompleteAsync();
		}
		var path = $"{BaseUrl}/{employee:D}/status-deactivation-check";
		var allowed = await GetAndReadAsync<EmployeeStatusDeactivationCheckResponse>(path);
		allowed.CanDeactivate.ShouldBeTrue();
		allowed.LibraryClearanceStatus.ShouldBe("Pending");
		allowed.LibraryOutstandingLoanCount.ShouldBe(1);

		using var hrOnly = Factory.CreateClient();
		hrOnly.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit);
		var restricted = await hrOnly.GetFromJsonAsync<EmployeeStatusDeactivationCheckResponse>(path, JsonOptions);
		restricted.ShouldNotBeNull();
		restricted.CanDeactivate.ShouldBeTrue();
		restricted.LibraryClearanceStatus.ShouldBe("Restricted");
		restricted.LibraryOutstandingLoanCount.ShouldBeNull();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_Error_For_Nonexistent_Employee()
	{
		var request = new EmployeeStatusUpdateRequest
		{
			EmployeeStatusType = 0,
			Remarks = "Test",
		};

		var missingId = Guid.NewGuid();
		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{missingId}/status", request, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		(await ReadStatusAsync(missingId)).ShouldBeNull();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Be_Idempotent_For_Same_Status()
	{
		var empId = await CreateActiveEmployeeAsync("StatusIdem");

		var request = new EmployeeStatusUpdateRequest
		{
			EmployeeStatusType = 0,
			Remarks = "Already active",
		};

		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/status", request, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	#endregion

	#region Tier 2 — Extended

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Transition_Through_Multiple_Statuses()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "StatusCycle");

		var inactiveReq = new EmployeeStatusUpdateRequest { EmployeeStatusType = 1, Remarks = "Inactive", EffectiveDate = TestEffectiveDate };
		var r1 = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/status", inactiveReq, JsonOptions);
		r1.StatusCode.ShouldBe(HttpStatusCode.OK);

		await SaveSalaryAsync(empId);

		var activeReq = new EmployeeStatusUpdateRequest { EmployeeStatusType = 0, Remarks = "Reactivated" };
		var r2 = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/status", activeReq, JsonOptions);
		r2.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await r2.Content.ReadFromJsonAsync<EmployeeStatusUpdateResponse>(JsonOptions);
		body.ShouldNotBeNull();
		body.CurrentStatus.ShouldBe(0);
		body.PreviousStatus.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Allow_Activating_Employee_After_Salary_Structure_Is_Configured()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "StatusActiveWithPayroll");
		await SaveSalaryAsync(empId);
		var readiness = await Client.GetFromJsonAsync<EmployeeActivationReadinessResponse>(
			$"{BaseUrl}/{empId}/activation-readiness", JsonOptions);
		readiness.ShouldNotBeNull();
		readiness.CanActivate.ShouldBeTrue();

		var toActive = new EmployeeStatusUpdateRequest { EmployeeStatusType = 0, Remarks = "Active now" };
		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/status", toActive, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Set_Left_And_Retired_Statuses()
	{
		var empLeft = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "StatusLeft");
		var leftReq = new EmployeeStatusUpdateRequest { EmployeeStatusType = 2, Remarks = "Employee left", EffectiveDate = TestEffectiveDate };
		var leftResp = await Client.PutAsJsonAsync($"{BaseUrl}/{empLeft}/status", leftReq, JsonOptions);
		leftResp.StatusCode.ShouldBe(HttpStatusCode.OK);
		var leftBody = await leftResp.Content.ReadFromJsonAsync<EmployeeStatusUpdateResponse>(JsonOptions);
		leftBody.ShouldNotBeNull();
		leftBody.CurrentStatus.ShouldBe(2);

		var empRetired = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "StatusRetired");
		var retiredReq = new EmployeeStatusUpdateRequest { EmployeeStatusType = 3, Remarks = "Employee retired", EffectiveDate = TestEffectiveDate };
		var retiredResp = await Client.PutAsJsonAsync($"{BaseUrl}/{empRetired}/status", retiredReq, JsonOptions);
		retiredResp.StatusCode.ShouldBe(HttpStatusCode.OK);
		var retiredBody = await retiredResp.Content.ReadFromJsonAsync<EmployeeStatusUpdateResponse>(JsonOptions);
		retiredBody.ShouldNotBeNull();
		retiredBody.CurrentStatus.ShouldBe(3);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Return_Deactivation_Check_For_Manager_With_Active_Direct_Reports()
	{
		var managerId = await CreateActiveEmployeeAsync("StatusCheckMgrBlock");
		var reportId = await CreateActiveEmployeeAsync("StatusCheckReport");

		(await Client.PutAsJsonAsync(
			$"{BaseUrl}/{reportId}/reporting-manager",
			new ReportingManagerRequest { ReportingManagerId = managerId.ToString() },
			JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.OK);

		var response = await Client.GetAsync($"{BaseUrl}/{managerId}/status-deactivation-check");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<EmployeeStatusDeactivationCheckResponse>(JsonOptions);
		body.ShouldNotBeNull();
		body.CanDeactivate.ShouldBeFalse();
		body.ActiveDirectReportCount.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Return_Deactivation_Check_Allowed_When_Direct_Reports_Are_Not_Active()
	{
		var managerId = await CreateActiveEmployeeAsync("StatusCheckMgrAllow");
		var reportId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "StatusCheckInactiveReport");

		(await Client.PutAsJsonAsync(
			$"{BaseUrl}/{reportId}/reporting-manager",
			new ReportingManagerRequest { ReportingManagerId = managerId.ToString() },
			JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.OK);

		(await Client.PutAsJsonAsync(
			$"{BaseUrl}/{reportId}/status",
			new EmployeeStatusUpdateRequest { EmployeeStatusType = 1, Remarks = "Inactive report", EffectiveDate = TestEffectiveDate },
			JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.OK);

		var response = await Client.GetAsync($"{BaseUrl}/{managerId}/status-deactivation-check");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<EmployeeStatusDeactivationCheckResponse>(JsonOptions);
		body.ShouldNotBeNull();
		body.CanDeactivate.ShouldBeTrue();
		body.ActiveDirectReportCount.ShouldBe(0);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Block_Non_Active_Status_For_Manager_With_Active_Direct_Reports()
	{
		var managerId = await CreateActiveEmployeeAsync("StatusMgrBlock");
		var reportId = await CreateActiveEmployeeAsync("StatusMgrReport");

		var assignResponse = await Client.PutAsJsonAsync(
			$"{BaseUrl}/{reportId}/reporting-manager",
			new ReportingManagerRequest { ReportingManagerId = managerId.ToString() },
			JsonOptions);
		assignResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var response = await Client.PutAsJsonAsync(
			$"{BaseUrl}/{managerId}/status",
			new EmployeeStatusUpdateRequest { EmployeeStatusType = 1, Remarks = "Going inactive", EffectiveDate = TestEffectiveDate },
			JsonOptions);
		var rawPayload = await response.Content.ReadAsStringAsync();

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, rawPayload);
		rawPayload.ShouldContain("HR:Employee:010032");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Allow_Non_Active_Status_After_Direct_Reports_Are_Reassigned()
	{
		var managerId = await CreateActiveEmployeeAsync("StatusMgrSwapOld");
		var newManagerId = await CreateActiveEmployeeAsync("StatusMgrSwapNew");
		var reportId = await CreateActiveEmployeeAsync("StatusMgrSwapReport");

		(await Client.PutAsJsonAsync(
			$"{BaseUrl}/{reportId}/reporting-manager",
			new ReportingManagerRequest { ReportingManagerId = managerId.ToString() },
			JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await Client.PutAsJsonAsync(
			$"{BaseUrl}/{reportId}/reporting-manager",
			new ReportingManagerRequest { ReportingManagerId = newManagerId.ToString() },
			JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.OK);

		var response = await Client.PutAsJsonAsync(
			$"{BaseUrl}/{managerId}/status",
			new EmployeeStatusUpdateRequest { EmployeeStatusType = 1, Remarks = "No active reports now", EffectiveDate = TestEffectiveDate },
			JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	[Theory]
	[InlineData(2)]
	[InlineData(3)]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Block_Left_And_Retired_Status_For_Manager_With_Active_Direct_Reports(int status)
	{
		var managerId = await CreateActiveEmployeeAsync($"StatusMgrBlock{status}");
		var reportId = await CreateActiveEmployeeAsync($"StatusMgrReport{status}");

		(await Client.PutAsJsonAsync(
			$"{BaseUrl}/{reportId}/reporting-manager",
			new ReportingManagerRequest { ReportingManagerId = managerId.ToString() },
			JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.OK);

		var response = await Client.PutAsJsonAsync(
			$"{BaseUrl}/{managerId}/status",
			new EmployeeStatusUpdateRequest { EmployeeStatusType = status, Remarks = "Manager unavailable", EffectiveDate = TestEffectiveDate },
			JsonOptions);
		var rawPayload = await response.Content.ReadAsStringAsync();

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, rawPayload);
		rawPayload.ShouldContain("HR:Employee:010032");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Reject_Invalid_Status_Value()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "StatusBad");

		var profile = await Client.GetStringAsync($"{BaseUrl}/{empId}/personal-info");
		var before = (await ReadStatusAsync(empId)).ShouldNotBeNull();
		var request = new EmployeeStatusUpdateRequest { EmployeeStatusType = 99, Remarks = "Invalid" };
		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/status", request, JsonOptions);

		await response.ShouldRejectFieldsAsync("employeeStatusType", "effectiveDate");
		(await Client.GetStringAsync($"{BaseUrl}/{empId}/personal-info")).ShouldBe(profile);
		var after = (await ReadStatusAsync(empId)).ShouldNotBeNull();
		after.EmployeeStatusType.ShouldBe(before.EmployeeStatusType);
		after.StatusEffectiveDate.ShouldBe(before.StatusEffectiveDate);
		after.StatusLastChangedAt.ShouldBe(before.StatusLastChangedAt);
		after.ChangeReason.ShouldBe(before.ChangeReason);
	}

	#endregion

	private async Task<Guid> CreateActiveEmployeeAsync(string suffix)
	{
		var employeeId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, suffix);
		await SaveSalaryAsync(employeeId);
		var response = await Client.PutAsJsonAsync(
			$"{BaseUrl}/{employeeId}/status",
			new EmployeeStatusUpdateRequest { EmployeeStatusType = 0, Remarks = "Test payroll setup complete" },
			JsonOptions);
		var payload = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
		return employeeId;
	}

	private async Task SaveSalaryAsync(Guid employeeId)
	{
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(Factory);
		var templates = await Client.GetFromJsonAsync<SalaryTemplateListDto>(
			"/api/payroll/salary-templates/active", JsonOptions);
		var template = templates!.Items.First(x => x.IsDefault);
		var version = template.EditableVersion;
		var now = DateTime.UtcNow;
		var response = await Client.PutAsJsonAsync(
			$"/api/payroll/employees/{employeeId}/compensation",
			await PayrollTestHelper.BindEsiPolicyVersionAsync(Client, new SaveEmployeeCompensationDto
			{
				StatutoryProfile = "IN-GJ",
				TemplateVersionId = version.Id,
				SalaryBasis = version.DefaultSalaryBasis,
				ProtectionPolicy = version.DefaultProtectionPolicy,
				MonthlyAmount = 50000m,
				EffectiveMonth = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc),
				PfApplicable = version.DefaultPfApplicable,
				PfRuleId = version.DefaultPfRuleId,
				PfEnrollment = new() { Membership = version.DefaultPfApplicable ? "EXISTING_MEMBER" : "NOT_MEMBER" },
				IdempotencyKey = Guid.NewGuid().ToString("N")
			}),
			JsonOptions);
		var payload = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
	}
}
