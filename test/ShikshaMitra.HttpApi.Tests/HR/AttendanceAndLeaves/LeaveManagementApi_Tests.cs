using ClosedXML.Excel;
using System.IO;
using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Middleware;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.ReportingManagerInfo;
using ShikshaMitra.HR.Employees.Status;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.Settings;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.HR;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SettingManagement;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public partial class LeaveManagementApi_Tests : ShikshaMitraApiTestBase
{
	private const string BaseUrl = "/api/leave-management";
	private const string LeavePoliciesUrl = "/api/leave-policies";
	private static readonly Guid TestAcademicYearId = Guid.Parse("00000000-0000-0000-0000-000000000030");
	private Guid AcademicYearId => Factory.SeededAcademicYearId != Guid.Empty ? Factory.SeededAcademicYearId : TestAcademicYearId;

	public LeaveManagementApi_Tests(ShikshaMitraApiTestFactory factory) : base(factory) { }

	[Theory]
	[InlineData("duplicate")]
	[InlineData("inactive")]
	[InlineData("reassigned")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Invalidated_employee_links_deny_leave_reads_and_cancellation(string change)
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"Actor{Guid.NewGuid():N}");
		var policy = await CreateLeavePolicyFixtureAsync("Identity");
		var rule = policy.Rules.Single(item => item.PaidType == "Paid");
		var (start, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var request = await SeedPendingLeaveRequestAsync(employee.Id, policy.Id, rule.Id, LeavePaidType.Paid,
			DateTime.SpecifyKind(FirstNonSunday(start), DateTimeKind.Utc), "Verify current identity");
		var userId = employee.UserId!.Value;
		using var caller = CreateClientAs(userId);
		caller.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "teacher");
		(await caller.GetAsync($"{BaseUrl}/my/{request}")).StatusCode.ShouldBe(HttpStatusCode.OK);

		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			if (change == "inactive")
			{
				var users = services.GetRequiredService<IRepository<IdentityUser, Guid>>();
				var user = await users.GetAsync(userId);
				user.SetIsActive(false);
				await users.UpdateAsync(user);
			}
			else
			{
				var other = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"Other{Guid.NewGuid():N}");
				var employees = services.GetRequiredService<IEmployeeRepository>();
				var profile = await employees.GetAsync(change == "duplicate" ? other.Id : employee.Id);
				caller.DefaultRequestHeaders.Add(TestAuthHandler.TestEmailHeader, profile.Email!);
				typeof(Employee).GetProperty(nameof(Employee.UserId))!.SetValue(profile, change == "duplicate" ? userId : other.UserId);
				await employees.UpdateAsync(profile);
			}
			await unit.CompleteAsync();
		}

		var denial = change == "inactive" ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden;
		foreach (var path in new[] { $"/my/{request}", $"/balances?academicYearId={AcademicYearId}&employeeId={employee.Id}",
			$"/export?academicYearId={AcademicYearId}" })
		{
			using var read = await caller.GetAsync(BaseUrl + path);
			read.StatusCode.ShouldBe(denial, path);
		}
		(await caller.GetAsync("/api/employees/reporting-manager/my/employees")).StatusCode.ShouldBe(denial);
		(await caller.DeleteAsync($"{BaseUrl}/my/{request}")).StatusCode.ShouldBe(denial);
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var unchanged = await admin.GetFromJsonAsync<LeaveRequestDetailsResponse>($"{BaseUrl}/{request}", JsonOptions);
		unchanged!.Status.ShouldBe("PENDING");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Unlinked_email_must_not_resolve_a_self_service_employee()
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"Unlinked{Guid.NewGuid():N}");
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		var repository = scope.ServiceProvider.GetRequiredService<IEmployeeRepository>();
		var profile = await repository.GetAsync(employee.Id);
		typeof(Employee).GetProperty(nameof(Employee.UserId))!.SetValue(profile, null);
		await repository.UpdateAsync(profile, autoSave: true);
		using var caller = CreateClientAs(employee.UserId!.Value);
		caller.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "teacher");
		caller.DefaultRequestHeaders.Add(TestAuthHandler.TestEmailHeader, profile.Email!);
		using var response = await caller.GetAsync($"{BaseUrl}/my?academicYearId={AcademicYearId}");
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
		(await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString()
			.ShouldBe(HRErrorCodes.LeaveEmployeeNotFound);
	}

	[Theory]
	[InlineData("admin")]
	[InlineData("Administrator")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Role_claim_without_membership_must_not_grant_leave_admin_access(string role)
	{
		using var caller = CreateClientAs(Guid.NewGuid());
		caller.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, role);
		using var response = await caller.GetAsync($"{BaseUrl}?academicYearId={AcademicYearId}");
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	private async Task<(Guid UserId, string Code, DateTime Start, Guid First, Guid Last, Guid Next)> SeedLeaveRangeAsync()
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"LeaveRange{Guid.NewGuid():N}");
		var policy = await CreateLeavePolicyFixtureAsync("Range");
		var rule = policy.Rules.Single(item => item.PaidType == "Paid");
		var (yearStart, yearEnd) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var start = new DateTime(yearStart.Year, yearStart.Month, 5, 0, 0, 0, DateTimeKind.Utc).AddMonths(1);
		var first = await SeedAsync(start, "Start request");
		var last = await SeedAsync(start.AddDays(5), "End request");
		var next = await SeedAsync(start.AddMonths(1), "Next month");
		await SeedAsync(DateTime.SpecifyKind(yearStart.AddDays(-1), DateTimeKind.Utc), "Previous year");
		await SeedAsync(DateTime.SpecifyKind(yearEnd.AddDays(1), DateTimeKind.Utc), "Following year");
		return (employee.UserId!.Value, employee.EmployeeCode!, start, first, last, next);

		Task<Guid> SeedAsync(DateTime date, string reason) =>
			SeedPendingLeaveRequestAsync(employee.Id, policy.Id, rule.Id, LeavePaidType.Paid, date, reason);
	}

	private async Task AssertScopedExportAsync(bool monthly)
	{
		var range = await SeedLeaveRangeAsync();
		using var caller = CreateClientAs(range.UserId);
		var month = monthly ? $"&month-year={range.Start:yyyy-MM-dd}" : "";
		using var response = await caller.GetAsync($"{BaseUrl}/export?academicYearId={AcademicYearId}{month}");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		response.Content.Headers.ContentType!.MediaType.ShouldBe("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
		using var book = new XLWorkbook(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
		var sheet = book.Worksheet("Leave requests");
		sheet.Row(1).CellsUsed().Select(cell => cell.GetString()).ShouldBe(new[]
		{
			"Request #", "Name", "Staff code", "Paid type", "Start date", "End date", "Days", "Organization", "Description", "Status"
		});
		var rows = sheet.RowsUsed().Skip(1).ToList();
		rows.ShouldAllBe(row => row.Cell(3).GetString() == range.Code);
		string[] expected = monthly ? ["Start request", "End request"] : ["Start request", "End request", "Next month"];
		rows.Select(row => row.Cell(9).GetString()).ShouldBe(expected, ignoreOrder: true);
	}

	#region Tier 0 — Critical

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Get_Leave_Request_List()
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"LeavePaging{Guid.NewGuid():N}");
		var policy = await CreateLeavePolicyFixtureAsync("Monthly");
		var rule = policy.Rules.Single(item => item.PaidType == "Paid");
		var (yearStart, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var start = new DateTime(yearStart.Year, yearStart.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1);
		var expected = new Guid[11];
		for (var index = 0; index < expected.Length; index++)
			expected[index] = await SeedPendingLeaveRequestAsync(employee.Id, policy.Id, rule.Id, LeavePaidType.Paid,
				start.AddDays(index), $"Request {index + 1}");
		await SeedPendingLeaveRequestAsync(employee.Id, policy.Id, rule.Id, LeavePaidType.Paid, start.AddMonths(1), "Next month");

		using var caller = CreateClientAs(employee.UserId!.Value);
		var actual = new System.Collections.Generic.List<Guid>();
		for (var page = 1; page <= 2; page++)
		{
			var result = await caller.GetFromJsonAsync<LeaveManagementListResponse>(
				$"{BaseUrl}?academicYearId={AcademicYearId}&month-year={start:yyyy-MM-dd}&page={page}&pageSize=10", JsonOptions);
			result!.CurrentPage.ShouldBe(page);
			result.TotalCount.ShouldBe(expected.Length);
			result.TotalPages.ShouldBe(2);
			result.Items.Count.ShouldBe(page == 1 ? 10 : 1);
			actual.AddRange(result.Items.Select(item => item.Id));
		}
		actual.ShouldBe(expected, ignoreOrder: true);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Get_Leave_Request_List_Without_MonthYear_Full_Academic_Year()
	{
		var range = await SeedLeaveRangeAsync();
		using var caller = CreateClientAs(range.UserId);
		var result = await caller.GetFromJsonAsync<LeaveManagementListResponse>(
			$"{BaseUrl}?academicYearId={AcademicYearId}&page=1&pageSize=10", JsonOptions);
		result!.TotalCount.ShouldBe(3);
		result.Items.Select(item => item.Id).ShouldBe(new[] { range.First, range.Last, range.Next }, ignoreOrder: true);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Year_End_Settlement_Endpoints_Should_Return_Run_Contract()
	{
		var previewResponse = await Client.PostAsJsonAsync(
			$"{BaseUrl}/year-end-settlements/preview",
			new { AcademicYearId },
			JsonOptions);
		var previewPayload = await previewResponse.Content.ReadAsStringAsync();

		previewResponse.StatusCode.ShouldBe(HttpStatusCode.OK, previewPayload);
		var preview = JsonSerializer.Deserialize<JsonElement>(previewPayload, JsonOptions);
		preview.TryGetProperty("id", out var idProperty).ShouldBeTrue(previewPayload);
		preview.TryGetProperty("status", out _).ShouldBeTrue(previewPayload);
		preview.TryGetProperty("items", out var itemsProperty).ShouldBeTrue(previewPayload);
		itemsProperty.ValueKind.ShouldBe(JsonValueKind.Array);

		var runId = idProperty.GetGuid();
		var listResponse = await Client.GetAsync($"{BaseUrl}/year-end-settlements?academicYearId={AcademicYearId}");
		var listPayload = await listResponse.Content.ReadAsStringAsync();
		listResponse.StatusCode.ShouldBe(HttpStatusCode.OK, listPayload);
		var list = JsonSerializer.Deserialize<JsonElement>(listPayload, JsonOptions);
		list.ValueKind.ShouldBe(JsonValueKind.Array);
		list.EnumerateArray().ShouldContain(x => x.GetProperty("id").GetGuid() == runId);

		var detailResponse = await Client.GetAsync($"{BaseUrl}/year-end-settlements/{runId}");
		var detailPayload = await detailResponse.Content.ReadAsStringAsync();
		detailResponse.StatusCode.ShouldBe(HttpStatusCode.OK, detailPayload);
		var detail = JsonSerializer.Deserialize<JsonElement>(detailPayload, JsonOptions);
		detail.GetProperty("id").GetGuid().ShouldBe(runId);
		detail.TryGetProperty("totalCarriedDays", out _).ShouldBeTrue(detailPayload);
		detail.TryGetProperty("totalEncashedDays", out _).ShouldBeTrue(detailPayload);
		detail.TryGetProperty("totalEncashmentAmount", out _).ShouldBeTrue(detailPayload);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Get_My_Leave_Request_List_With_PageSize_100()
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"MyLeaveList{Guid.NewGuid():N}");
		employee.UserId.ShouldNotBeNull();
		var policy = await CreateLeavePolicyFixtureAsync("MyLeaveList");
		var paidRule = policy.Rules.Single(rule => rule.PaidType == "Paid");
		var (startDate, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var leaveDate = FirstNonSunday(startDate);
		var leaveId = await SeedPendingLeaveRequestAsync(
			employee.Id,
			policy.Id,
			paidRule.Id,
			LeavePaidType.Paid,
			leaveDate,
			"My leave list regression request");
		var secondLeaveId = await SeedPendingLeaveRequestAsync(
			employee.Id,
			policy.Id,
			paidRule.Id,
			LeavePaidType.Paid,
			FirstNonSunday(leaveDate.AddDays(1)),
			"Second request for the same employee on the page");
		using var employeeClient = CreateClientAs(employee.UserId.Value);

		var response = await employeeClient.GetAsync(
			$"{BaseUrl}/my?academicYearId={AcademicYearId}&page=1&pageSize=100");
		var rawPayload = await response.Content.ReadAsStringAsync();

		response.StatusCode.ShouldBe(HttpStatusCode.OK, rawPayload);
		var payload = JsonSerializer.Deserialize<LeaveManagementListResponse>(rawPayload, JsonOptions);
		payload.ShouldNotBeNull();
		payload.CurrentPage.ShouldBe(1);
		payload.PageSize.ShouldBe(100);
		payload.Items.ShouldContain(x => x.Id == leaveId);
		payload.Items.ShouldContain(x => x.Id == secondLeaveId);
		payload.Items.ShouldAllBe(x => x.EmployeeId == employee.Id);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task List_Response_Should_Have_TotalCount_And_Items_When_Ok()
	{
		var range = await SeedLeaveRangeAsync();
		using var caller = CreateClientAs(range.UserId);
		var json = await caller.GetFromJsonAsync<JsonElement>(
			$"{BaseUrl}?academicYearId={AcademicYearId}&month-year={range.Start:yyyy-MM-dd}&page=1&pageSize=10", JsonOptions);
		json.GetProperty("totalCount").GetInt32().ShouldBe(2);
		var items = json.GetProperty("items");
		items.GetArrayLength().ShouldBe(2);
		foreach (var item in items.EnumerateArray())
			item.GetProperty("publicId").GetInt32().ShouldBeGreaterThan(0);
	}

	#endregion

	#region Tier 1 — Important

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Leave_Request_By_Id_Returns_NotFound_For_Random_Guid()
	{
		var response = await Client.GetAsync($"{BaseUrl}/{Guid.NewGuid()}");

		response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Delete_Returns_NotFound_For_Random_Guid()
	{
		var response = await Client.DeleteAsync($"{BaseUrl}/{Guid.NewGuid()}");

		response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_403_With_HR_Leave_020006_When_NonAdmin_User_Has_No_Employee_Profile()
	{
		var (startDate, endDate) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		using var unmappedUserClient = Factory.CreateClient();
		unmappedUserClient.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, Guid.NewGuid().ToString());
		unmappedUserClient.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Teacher");

		using var form = new MultipartFormDataContent();
		form.Add(new StringContent(Guid.NewGuid().ToString()), "leavePolicyId");
		form.Add(new StringContent(startDate.ToString("yyyy-MM-dd")), "startDate");
		form.Add(new StringContent(endDate.ToString("yyyy-MM-dd")), "endDate");
		form.Add(new StringContent("Planned leave request"), "reason");
		var fileContent = new ByteArrayContent(new byte[] { 0x89, 0x50, 0x4E, 0x47 });
		form.Add(fileContent, "attachment.File", "proof.png");

		var response = await unmappedUserClient.PostAsync($"{BaseUrl}?academicYearId={AcademicYearId}", form);
		var rawPayload = await response.Content.ReadAsStringAsync();

		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, rawPayload);

		var payload = JsonSerializer.Deserialize<JsonElement>(rawPayload);
		payload.GetProperty("errorCode").GetString().ShouldBe(HRErrorCodes.LeaveEmployeeNotFound);
		payload.GetProperty("detail").GetString()
			.ShouldBe("Current user is not linked to a staff profile, so this leave action is not allowed.");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Verified_admin_without_employee_profile_reaches_missing_target_validation()
	{
		var (startDate, endDate) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		using var unmappedAdminClient = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());

		using var form = new MultipartFormDataContent();
		form.Add(new StringContent(Guid.NewGuid().ToString()), "forEmployeeId");
		form.Add(new StringContent(Guid.NewGuid().ToString()), "leavePolicyId");
		form.Add(new StringContent(startDate.ToString("yyyy-MM-dd")), "startDate");
		form.Add(new StringContent(endDate.ToString("yyyy-MM-dd")), "endDate");
		form.Add(new StringContent("Planned leave request"), "reason");

		var response = await unmappedAdminClient.PostAsync($"{BaseUrl}?academicYearId={AcademicYearId}", form);
		var rawPayload = await response.Content.ReadAsStringAsync();

		response.StatusCode.ShouldBe(HttpStatusCode.NotFound, rawPayload);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Create_Leave_With_Direct_File_Form_Field()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (startDate, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"DirectFileLeave{Guid.NewGuid():N}", dateOfJoining: startDate);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var leaveDate = FirstNonSunday(startDate);

		using var form = new MultipartFormDataContent();
		form.Add(new StringContent(employee.Id.ToString()), "forEmployeeId");
		form.Add(new StringContent("Unpaid"), "paidType");
		form.Add(new StringContent(leaveDate.ToString("yyyy-MM-dd")), "startDate");
		form.Add(new StringContent(leaveDate.ToString("yyyy-MM-dd")), "endDate");
		form.Add(new StringContent("Direct file attachment leave request"), "reason");
		byte[] proof = [0x89, 0x50, 0x4E, 0x47];
		var fileContent = new ByteArrayContent(proof);
		form.Add(fileContent, "file", "proof.png");

		var response = await admin.PostAsync($"{BaseUrl}?academicYearId={AcademicYearId}", form);
		var rawPayload = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.Created, rawPayload);
		var created = JsonSerializer.Deserialize<LeaveRequestCreatedResponse>(rawPayload, JsonOptions);
		created.ShouldNotBeNull();

		var detailResponse = await admin.GetAsync($"{BaseUrl}/{created.Id}");
		var detailPayload = await detailResponse.Content.ReadAsStringAsync();
		detailResponse.StatusCode.ShouldBe(HttpStatusCode.OK, detailPayload);
		var detail = JsonSerializer.Deserialize<LeaveRequestDetailsResponse>(detailPayload, JsonOptions);
		detail.ShouldNotBeNull();
		detail.AttachmentUrl.ShouldBe($"{BaseUrl}/{created.Id}/attachment");
		var attachment = await admin.GetFromJsonAsync<LeaveAttachmentDto>(detail.AttachmentUrl);
		attachment.ShouldNotBeNull();
		attachment.FileContent.ShouldBe(proof);
		attachment.ContentType.ShouldBe("image/png");
		(await admin.GetByteArrayAsync($"{detail.AttachmentUrl}/download")).ShouldBe(proof);

		using var employeeClient = CreateClientAs(employee.UserId!.Value);
		employeeClient.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "teacher");
		var own = await employeeClient.GetFromJsonAsync<LeaveRequestDetailsResponse>($"{BaseUrl}/my/{created.Id}", JsonOptions);
		own.ShouldNotBeNull();
		own.AttachmentUrl.ShouldBe($"{BaseUrl}/my/{created.Id}/attachment");
		(await employeeClient.GetByteArrayAsync($"{own.AttachmentUrl}/download")).ShouldBe(proof);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("first")]
	[InlineData("second")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Admin_Should_Create_Auto_Approved_Leave_When_Resolved_Rule_Does_Not_Require_Approval(string? half)
	{
		var (startDate, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var leaveDate = FirstNonSunday(startDate);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(
			Client,
			$"AutoApproveLeave{Guid.NewGuid():N}",
			dateOfJoining: leaveDate.AddDays(-1));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var policy = await CreateLeavePolicyFixtureAsync("AutoApprove", unpaidRequiresApproval: false);
		await AssignLeavePolicyOverrideAsync(employee.Id, policy.Id, leaveDate);

		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		using var form = new MultipartFormDataContent();
		form.Add(new StringContent(employee.Id.ToString()), "forEmployeeId");
		form.Add(new StringContent("Unpaid"), "paidType");
		form.Add(new StringContent(leaveDate.ToString("yyyy-MM-dd")), "startDate");
		form.Add(new StringContent(leaveDate.ToString("yyyy-MM-dd")), "endDate");
		form.Add(new StringContent("Auto-approval leave request"), "reason");
		LeaveHalfDayPreviewDto? preview = null;
		if (half is not null)
		{
			await EmployeeTestHelper.SetWorkShiftForTestAsync(Factory, employee.Id, EmployeeTestHelper.DefaultShiftId);
			preview = await admin.GetFromJsonAsync<LeaveHalfDayPreviewDto>(
				$"{BaseUrl}/half-day-preview?academicYearId={AcademicYearId}&date={leaveDate:yyyy-MM-dd}&shiftHalf={half}&employeeId={employee.Id}", JsonOptions);
			preview.ShouldNotBeNull();
			form.Add(new StringContent("true"), "halfDay");
			form.Add(new StringContent(half), "shiftHalf");
			form.Add(new StringContent(preview.LeaveStart), "confirmedLeaveStart");
			form.Add(new StringContent(preview.LeaveEnd), "confirmedLeaveEnd");
			form.Add(new StringContent(preview.ExpectedWorkStart), "confirmedExpectedWorkStart");
			form.Add(new StringContent(preview.ExpectedWorkEnd), "confirmedExpectedWorkEnd");
			form.Add(new StringContent(preview.SchoolTimeZoneId), "confirmedSchoolTimeZoneId");
		}

		var response = await admin.PostAsync($"{BaseUrl}?academicYearId={AcademicYearId}", form);
		var rawPayload = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.Created, rawPayload);
		var created = JsonSerializer.Deserialize<LeaveRequestCreatedResponse>(rawPayload, JsonOptions);
		created.ShouldNotBeNull();
		created.Status.ShouldBe("APPROVED");

		var detailResponse = await admin.GetAsync($"{BaseUrl}/{created.Id}");
		var detailPayload = await detailResponse.Content.ReadAsStringAsync();
		detailResponse.StatusCode.ShouldBe(HttpStatusCode.OK, detailPayload);
		var detail = JsonSerializer.Deserialize<LeaveRequestDetailsResponse>(detailPayload, JsonOptions);
		detail.ShouldNotBeNull();
		detail.Status.ShouldBe("APPROVED");
		detail.PaidType.ShouldBe("Unpaid");
		detail.LeavePolicyId.ShouldBe(policy.Id);
		detail.HalfDay.ShouldBe(half is not null);
		detail.HalfDaySession.ShouldBeNull();
		detail.ShiftHalf.ShouldBe(half);
		detail.ApprovedLeaveStart.ShouldBe(preview?.LeaveStart);
		detail.ApprovedLeaveEnd.ShouldBe(preview?.LeaveEnd);
		detail.ApprovedLeaveUnits.ShouldBe(half is not null ? 0.5m : 1m);
		await ExpectLeaveErrorAsync(
			await SubmitLeaveAsync(admin, employee.Id, leaveDate, leaveDate, paidType: "Paid"),
			HRErrorCodes.LeaveOverlap);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Legacy_LeaveTypeId_Create_Payload()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (startDate, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "LegacyLeaveTypePayload", dateOfJoining: startDate);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);

		using var form = new MultipartFormDataContent();
		form.Add(new StringContent(employee.Id.ToString()), "forEmployeeId");
		form.Add(new StringContent(Guid.NewGuid().ToString()), "leaveTypeId");
		form.Add(new StringContent(startDate.ToString("yyyy-MM-dd")), "startDate");
		form.Add(new StringContent(startDate.AddDays(1).ToString("yyyy-MM-dd")), "endDate");
		form.Add(new StringContent("Legacy leave type payload"), "reason");

		var response = await admin.PostAsync($"{BaseUrl}?academicYearId={AcademicYearId}", form);
		var rawPayload = await response.Content.ReadAsStringAsync();

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, rawPayload);
		var payload = JsonSerializer.Deserialize<JsonElement>(rawPayload);
		payload.GetProperty("errorCode").GetString().ShouldBe(HRErrorCodes.LeavePolicyRuleNotFound);
		rawPayload.ToLowerInvariant().ShouldContain("paidtype");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Create_When_PaidType_Is_Missing()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (startDate, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "MissingPaidTypeLeave", dateOfJoining: startDate);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);

		using var form = new MultipartFormDataContent();
		form.Add(new StringContent(employee.Id.ToString()), "forEmployeeId");
		form.Add(new StringContent(startDate.ToString("yyyy-MM-dd")), "startDate");
		form.Add(new StringContent(startDate.AddDays(1).ToString("yyyy-MM-dd")), "endDate");
		form.Add(new StringContent("Missing paid type request"), "reason");

		var response = await admin.PostAsync($"{BaseUrl}?academicYearId={AcademicYearId}", form);
		var rawPayload = await response.Content.ReadAsStringAsync();

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, rawPayload);
		var payload = JsonSerializer.Deserialize<JsonElement>(rawPayload);
		payload.GetProperty("errorCode").GetString().ShouldBe(HRErrorCodes.LeavePolicyRuleNotFound);
		rawPayload.ToLowerInvariant().ShouldContain("paidtype");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Create_For_Inactive_Employee()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var inactiveEmployee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "InactiveLeave");
		var inactiveRequest = new EmployeeStatusUpdateRequest
		{
			EmployeeStatusType = 1,
			Remarks = "Inactive employee should not be selectable for leave",
			EffectiveDate = DateOnly.FromDateTime(DateTime.UtcNow)
		};
		(await admin.PutAsJsonAsync($"/api/employees/{inactiveEmployee.Id}/status", inactiveRequest, JsonOptions))
			.EnsureSuccessStatusCode();

		var (startDate, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		using var form = new MultipartFormDataContent();
		form.Add(new StringContent(inactiveEmployee.Id.ToString()), "forEmployeeId");
		form.Add(new StringContent(Guid.NewGuid().ToString()), "leavePolicyId");
		form.Add(new StringContent(startDate.ToString("yyyy-MM-dd")), "startDate");
		form.Add(new StringContent(startDate.AddDays(1).ToString("yyyy-MM-dd")), "endDate");
		form.Add(new StringContent("Planned leave request"), "reason");

		var response = await admin.PostAsync($"{BaseUrl}?academicYearId={AcademicYearId}", form);
		var rawPayload = await response.Content.ReadAsStringAsync();

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, rawPayload);
		var payload = JsonSerializer.Deserialize<JsonElement>(rawPayload);
		payload.GetProperty("errorCode").GetString().ShouldBe(HRErrorCodes.LeaveTargetEmployeeInactive);
	}

	[Fact]
	public async Task Admin_cannot_approve_leave_for_their_own_employee_record()
	{
		var actor = await Factory.SeedVerifiedLeaveAdminAsync();
		using var admin = CreateClientAs(actor);
		var (start, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var date = FirstNonSunday(start);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"AdminSelfLeave{Guid.NewGuid():N}", dateOfJoining: start);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var policy = await CreateLeavePolicyFixtureAsync("AdminSelfLeave");
		var rule = policy.Rules.Single(x => x.PaidType == "Paid");
		var id = await SeedPendingLeaveRequestAsync(employee.Id, policy.Id, rule.Id, LeavePaidType.Paid, date, "Payroll boundary");
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		var repository = scope.ServiceProvider.GetRequiredService<IEmployeeRepository>();
		var profile = await repository.GetAsync(employee.Id);
		typeof(Employee).GetProperty(nameof(Employee.UserId))!.SetValue(profile, actor);
		await repository.UpdateAsync(profile, autoSave: true);
		using var result = await admin.PatchAsJsonAsync($"{BaseUrl}/{id}/approve", new LeaveApprovalRequestDto { Remarks = "Reviewed" }, JsonOptions);
		result.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Locked_payroll_rejects_leave_changes_without_mutation(bool cancel)
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (start, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var date = FirstNonSunday(start);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"LockLeave{Guid.NewGuid():N}", dateOfJoining: start);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var policy = await CreateLeavePolicyFixtureAsync("LockedLeave");
		var rule = policy.Rules.Single(x => x.PaidType == "Paid");
		var id = await SeedPendingLeaveRequestAsync(employee.Id, policy.Id, rule.Id, LeavePaidType.Paid, date, "Payroll boundary");
		var url = $"{BaseUrl}/{id}";
		var input = new LeaveApprovalRequestDto { Remarks = "Reviewed" };
		if (cancel) (await admin.PatchAsJsonAsync($"{url}/approve", input, JsonOptions)).EnsureSuccessStatusCode();

		using (var scope = Factory.Services.CreateScope())
		{
			var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
			using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
			using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var snapshot = new PayrollRunItemSnapshot(Guid.NewGuid(), tenant, date.ToString("yyyy-MM"), employee.Id);
			snapshot.MarkLocked();
			await scope.ServiceProvider.GetRequiredService<IRepository<PayrollRunItemSnapshot, Guid>>().InsertAsync(snapshot, true);
			await unit.CompleteAsync();
		}

		using var response = cancel ? await admin.DeleteAsync(url) : await admin.PatchAsJsonAsync($"{url}/approve", input, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		(await response.Content.ReadAsStringAsync()).ShouldContain("HR:Leave:PayrollLocked");
		var detail = await admin.GetFromJsonAsync<LeaveRequestDetailsResponse>(url, JsonOptions);
		detail!.Status.ShouldBe(cancel ? "APPROVED" : "PENDING");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Admin_Should_Create_Employee_Leave_And_Approve_It()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (startDate, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var leaveDate = FirstNonSunday(startDate);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(
			Client, $"AdminApproveLeave{Guid.NewGuid():N}", dateOfJoining: startDate);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var policy = await CreateLeavePolicyFixtureAsync("AdminApprove");
		var paidRule = policy.Rules.Single(rule => rule.PaidType == "Paid");
		var created = await SeedPendingLeaveRequestAsync(
			employee.Id,
			policy.Id,
			paidRule.Id,
			LeavePaidType.Paid,
			leaveDate,
			"Admin created leave for approval");

		var response = await admin.PatchAsJsonAsync(
			$"{BaseUrl}/{created}/approve",
			new LeaveApprovalRequestDto { Remarks = "Approved by admin" },
			JsonOptions);
		var rawPayload = await response.Content.ReadAsStringAsync();

		response.StatusCode.ShouldBe(HttpStatusCode.OK, rawPayload);
		var approved = await response.Content.ReadFromJsonAsync<LeaveActionResponse>(JsonOptions);
		approved.ShouldNotBeNull();
		approved.Status.ShouldBe("APPROVED");

		var detailResponse = await admin.GetAsync($"{BaseUrl}/{created}");
		detailResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var detail = await detailResponse.Content.ReadFromJsonAsync<LeaveRequestDetailsResponse>(JsonOptions);
		detail.ShouldNotBeNull();
		detail.Status.ShouldBe("APPROVED");
		detail.PaidType.ShouldBe("Paid");
		detail.Remarks.ShouldBe("Approved by admin");
		detail.AppliedDate.ShouldNotBe(default);
		detail.ApprovedLeaveUnits.ShouldBeGreaterThan(0m);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Admin_Should_Cancel_Approved_Leave_Without_Hard_Delete()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (startDate, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var leaveDate = FirstNonSunday(startDate);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(
			Client, $"AdminCancelApproved{Guid.NewGuid():N}", dateOfJoining: startDate);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var policy = await CreateLeavePolicyFixtureAsync("AdminCancelApproved");
		var paidRule = policy.Rules.Single(rule => rule.PaidType == "Paid");
		var created = await SeedPendingLeaveRequestAsync(
			employee.Id,
			policy.Id,
			paidRule.Id,
			LeavePaidType.Paid,
			leaveDate,
			"Approved leave cancellation regression");

		var approveResponse = await admin.PatchAsJsonAsync(
			$"{BaseUrl}/{created}/approve",
			new LeaveApprovalRequestDto { Remarks = "Approved before cancellation" },
			JsonOptions);
		approveResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await approveResponse.Content.ReadAsStringAsync());

		var deleteResponse = await admin.DeleteAsync($"{BaseUrl}/{created}");
		var deletePayload = await deleteResponse.Content.ReadAsStringAsync();
		deleteResponse.StatusCode.ShouldBe(HttpStatusCode.OK, deletePayload);

		var detailResponse = await admin.GetAsync($"{BaseUrl}/{created}");
		var detailPayload = await detailResponse.Content.ReadAsStringAsync();
		detailResponse.StatusCode.ShouldBe(HttpStatusCode.OK, detailPayload);
		var detail = JsonSerializer.Deserialize<LeaveRequestDetailsResponse>(detailPayload, JsonOptions);
		detail.ShouldNotBeNull();
		detail.Status.ShouldBe("CANCELLED");
	}

	[Theory]
	[InlineData(null)]
	[InlineData(LeaveShiftHalf.First)]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Admin_Should_Create_Employee_Leave_And_Reject_It(LeaveShiftHalf? shiftHalf)
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"AdminRejectLeave{Guid.NewGuid():N}");
		var policy = await CreateLeavePolicyFixtureAsync("AdminReject");
		var paidRule = policy.Rules.Single(rule => rule.PaidType == "Paid");
		var (startDate, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var leaveDate = FirstNonSunday(startDate).AddDays(1);
		if (leaveDate.DayOfWeek == DayOfWeek.Sunday)
		{
			leaveDate = leaveDate.AddDays(1);
		}
		var created = await SeedPendingLeaveRequestAsync(
			employee.Id,
			policy.Id,
			paidRule.Id,
			LeavePaidType.Paid,
			leaveDate,
			"Admin created leave for rejection",
			shiftHalf);

		using var verifiedAdmin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var response = await verifiedAdmin.PatchAsJsonAsync(
			$"{BaseUrl}/{created}/reject",
			new LeaveRejectionRequestDto { Remarks = "Coverage unavailable" },
			JsonOptions);
		var rawPayload = await response.Content.ReadAsStringAsync();

		response.StatusCode.ShouldBe(HttpStatusCode.OK, rawPayload);
		var rejected = await response.Content.ReadFromJsonAsync<LeaveActionResponse>(JsonOptions);
		rejected.ShouldNotBeNull();
		rejected.Status.ShouldBe("REJECTED");

		if (shiftHalf.HasValue)
		{
			using var unrelatedClient = CreateClientAs(Guid.NewGuid());
			unrelatedClient.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "admin");
			var denied = await unrelatedClient.PatchAsJsonAsync(
				$"{BaseUrl}/{created}/reject",
				new LeaveRejectionRequestDto { Remarks = "Synthetic attempt outside scope" },
				JsonOptions);
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await denied.Content.ReadAsStringAsync());
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Admin_Without_Employee_Profile_Should_Get_400_When_Balances_Target_Is_Missing()
	{
		using var unmappedAdminClient = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());

		var response = await unmappedAdminClient.GetAsync($"{BaseUrl}/balances?academicYearId={AcademicYearId}");
		var rawPayload = await response.Content.ReadAsStringAsync();

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, rawPayload);
		var payload = JsonSerializer.Deserialize<JsonElement>(rawPayload);
		payload.GetProperty("errorCode").GetString().ShouldBe(HRErrorCodes.LeaveTargetEmployeeRequired);
		payload.GetProperty("detail").GetString()
			.ShouldBe("Select the staff member for this leave request.");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Invalid_Page_Parameters()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (startDate, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var monthYear = Uri.EscapeDataString(startDate.ToString("O"));
		var response = await admin.GetAsync(
			$"{BaseUrl}?academicYearId={AcademicYearId}&month-year={monthYear}&page=0&pageSize=10");

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_400_With_HR_Leave_020026_When_Month_Is_Outside_Academic_Year()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (academicYearStart, academicYearEnd) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var outsideMonth = new DateTime(academicYearEnd.Year, academicYearEnd.Month, 1).AddMonths(2);
		var monthYear = Uri.EscapeDataString(outsideMonth.ToString("O"));
		admin.DefaultRequestHeaders.Remove("Accept-Language");
		admin.DefaultRequestHeaders.Add("Accept-Language", "en-US");

		var response = await admin.GetAsync(
			$"{BaseUrl}?academicYearId={AcademicYearId}&month-year={monthYear}&page=1&pageSize=20");

		var rawPayload = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, rawPayload);

		var payload = JsonSerializer.Deserialize<JsonElement>(rawPayload);
		payload.GetProperty("errorCode").GetString().ShouldBe(HRErrorCodes.LeaveInvalidMonthForAcademicYear);
		var detail = payload.GetProperty("detail").GetString();
		detail.ShouldNotBeNullOrWhiteSpace();
		detail.ShouldContain(outsideMonth.ToString("yyyy-MM"));
		detail.ShouldContain(academicYearStart.ToString("yyyy-MM-dd"));
		detail.ShouldContain(academicYearEnd.ToString("yyyy-MM-dd"));
		detail.ShouldNotBe(ApiProblemDetailsMapper.GetDefaultDetail(StatusCodes.Status400BadRequest));
		admin.DefaultRequestHeaders.Remove("Accept-Language");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_200_For_InRange_Month()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (academicYearStart, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var inRangeMonth = new DateTime(academicYearStart.Year, academicYearStart.Month, 1);
		var monthYear = Uri.EscapeDataString(inRangeMonth.ToString("O"));

		var response = await admin.GetAsync(
			$"{BaseUrl}?academicYearId={AcademicYearId}&month-year={monthYear}&page=1&pageSize=20");

		var rawPayload = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.OK, rawPayload);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Invalid_PageSize_Parameters()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (startDate, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var monthYear = Uri.EscapeDataString(startDate.ToString("O"));
		var response = await admin.GetAsync(
			$"{BaseUrl}?academicYearId={AcademicYearId}&month-year={monthYear}&page=1&pageSize=0");

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Leave_Balances()
	{
		var (start, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"Balance{Guid.NewGuid():N}", dateOfJoining: start);
		using var caller = CreateClientAs(employee.UserId!.Value);
		var url = $"{BaseUrl}/balances?academicYearId={AcademicYearId}&employeeId={employee.Id}";
		var before = (await caller.GetFromJsonAsync<LeaveBalanceListDto>(url, JsonOptions))!.Items.Single(item => item.PaidType == "Paid");
		before.AccruedDays.ShouldNotBeNull();
		before.UsedDays.ShouldBe(0m);
		before.PendingDays.ShouldBe(0m);
		before.RemainingDays.ShouldBe(before.AccruedDays + before.CarryForwardDays);
		await SeedPendingLeaveRequestAsync(employee.Id, before.LeavePolicyId, before.LeavePolicyRuleId,
			LeavePaidType.Paid, DateTime.SpecifyKind(FirstNonSunday(start), DateTimeKind.Utc), "Pending balance");
		var after = (await caller.GetFromJsonAsync<LeaveBalanceListDto>(url, JsonOptions))!.Items.Single(item => item.PaidType == "Paid");
		after.PendingDays.ShouldBe(1m);
		after.UsedDays.ShouldBe(0m);
		after.RemainingDays.ShouldBe(before.RemainingDays);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Leave_Calendar()
	{
		var range = await SeedLeaveRangeAsync();
		using var caller = CreateClientAs(range.UserId);
		var ids = new Guid[2];
		for (var page = 1; page <= 2; page++)
		{
			var result = await caller.GetFromJsonAsync<LeaveManagementCalendarResultDto>(
				$"{BaseUrl}/calendar?academicYearId={AcademicYearId}&rangeStart={range.Start:yyyy-MM-dd}T00:00:00Z" +
				$"&rangeEnd={range.Start.AddDays(5):yyyy-MM-dd}T23:59:59Z&page={page}&pageSize=1", JsonOptions);
			result!.TotalCount.ShouldBe(2);
			ids[page - 1] = result.Items.ShouldHaveSingleItem().Id;
		}
		ids.ShouldBe(new[] { range.First, range.Last }, ignoreOrder: true);
	}

	[Theory]
	[InlineData("-07:00")]
	[InlineData("+05:30")]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Leave_Calendar_Should_Use_Inclusive_Business_Dates_Regardless_Of_Request_Offset(string offset)
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"LeaveCalendar{Guid.NewGuid():N}");
		var policy = await CreateLeavePolicyFixtureAsync("Calendar");
		var paidRule = policy.Rules.Single(rule => rule.PaidType == "Paid");
		var (yearStart, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var leaveDate = DateTime.SpecifyKind(FirstNonSunday(yearStart.AddDays(1)), DateTimeKind.Utc);
		var visibleLeave = await SeedPendingLeaveRequestAsync(
			employee.Id, policy.Id, paidRule.Id, LeavePaidType.Paid, leaveDate, "Visible calendar day");
		await SeedPendingLeaveRequestAsync(
			employee.Id, policy.Id, paidRule.Id, LeavePaidType.Paid, leaveDate.AddDays(-1), "Previous calendar day");
		await SeedPendingLeaveRequestAsync(
			employee.Id, policy.Id, paidRule.Id, LeavePaidType.Paid, leaveDate.AddDays(1), "Following calendar day");

		using var employeeClient = CreateClientAs(employee.UserId!.Value);
		employeeClient.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "teacher");
		var start = Uri.EscapeDataString($"{leaveDate:yyyy-MM-dd}T00:00:00{offset}");
		var end = Uri.EscapeDataString($"{leaveDate:yyyy-MM-dd}T23:59:59{offset}");
		using var response = await employeeClient.GetAsync(
			$"{BaseUrl}/calendar?academicYearId={AcademicYearId}&rangeStart={start}&rangeEnd={end}");
		var raw = await response.Content.ReadAsStringAsync();

		response.StatusCode.ShouldBe(HttpStatusCode.OK, raw);
		var calendar = JsonSerializer.Deserialize<LeaveManagementCalendarResultDto>(raw, JsonOptions)!;
		calendar.TotalCount.ShouldBe(1);
		var item = calendar.Items.ShouldHaveSingleItem();
		item.Id.ShouldBe(visibleLeave);
		item.StartDate.Date.ShouldBe(leaveDate);
		item.EndDate.Date.ShouldBe(leaveDate);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Leave_List_Includes_Indirect_Reports_After_A_Wide_Direct_Level()
	{
		var manager = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"WideLeaveManager{Guid.NewGuid():N}");
		var (directReportIds, indirectReportId, unrelatedEmployeeId) = await SeedWideReportingHierarchyAsync(manager.Id);
		var policy = await CreateLeavePolicyFixtureAsync("WideReporting");
		var rule = policy.Rules.Single(item => item.PaidType == "Paid");
		var (yearStart, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var leaveDate = DateTime.SpecifyKind(FirstNonSunday(yearStart.AddDays(1)), DateTimeKind.Utc);
		var visibleLeave = await SeedPendingLeaveRequestAsync(
			indirectReportId, policy.Id, rule.Id, LeavePaidType.Paid, leaveDate, "Indirect report leave");
		await SeedPendingLeaveRequestAsync(
			unrelatedEmployeeId, policy.Id, rule.Id, LeavePaidType.Paid, leaveDate, "Unrelated employee leave");

		using var managerClient = CreateClientAs(manager.UserId!.Value);
		managerClient.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "teacher");
		using var response = await managerClient.GetAsync(
			$"{BaseUrl}?academicYearId={AcademicYearId}&leavePolicyId={policy.Id}&status=Pending");
		var body = await response.Content.ReadAsStringAsync();

		response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
		var result = JsonSerializer.Deserialize<LeaveManagementListResponse>(body, JsonOptions)!;
		result.TotalCount.ShouldBe(1);
		result.Items.ShouldHaveSingleItem().Id.ShouldBe(visibleLeave);

		using var reportResponse = await managerClient.GetAsync("/api/employees/reporting-manager/my/employees");
		reportResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var hierarchy = await reportResponse.Content.ReadFromJsonAsync<EmployeesUnderManagerResponse>(JsonOptions);
		hierarchy.ShouldNotBeNull();
		hierarchy.Employees.Select(employee => employee.Id).ShouldBe(directReportIds.Append(indirectReportId));

		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		admin.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "staff");
		var verified = await admin.GetFromJsonAsync<EmployeesUnderManagerResponse>(
			$"/api/employees/reporting-manager/{manager.Id}/employees", JsonOptions);
		verified!.Employees.Select(employee => employee.Id).ShouldBe(directReportIds.Append(indirectReportId));
		(await admin.GetAsync("/api/employees/reporting-manager/my/employees")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Leave_Calendar_With_DateOnly_Range()
	{
		var range = await SeedLeaveRangeAsync();
		using var caller = CreateClientAs(range.UserId);
		var dates = await ReadAsync("");
		var timestamps = await ReadAsync("T00:00:00Z");
		dates.ShouldBe(new[] { range.First, range.Last }, ignoreOrder: true);
		timestamps.ShouldBe(dates);

		async Task<Guid[]> ReadAsync(string suffix)
		{
			var result = await caller.GetFromJsonAsync<LeaveManagementCalendarResultDto>(
				$"{BaseUrl}/calendar?academicYearId={AcademicYearId}&rangeStart={range.Start:yyyy-MM-dd}{suffix}" +
				$"&rangeEnd={range.Start.AddDays(5):yyyy-MM-dd}{suffix}", JsonOptions);
			result!.TotalCount.ShouldBe(2);
			return result.Items.Select(item => item.Id).ToArray();
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Leave_Export_Excel()
	{
		await AssertScopedExportAsync(monthly: true);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Leave_Export_Excel_Without_MonthYear()
	{
		await AssertScopedExportAsync(monthly: false);
	}

	private async Task<LeavePolicyResponse> CreateLeavePolicyFixtureAsync(
		string marker,
		bool unpaidRequiresApproval = true,
		bool allowNegativePaidBalance = false)
	{
		var (academicYearStart, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var policyRequest = new LeavePolicyCreateRequest
		{
			PolicyTitle = $"{marker}-Policy-{Guid.NewGuid():N}",
			Status = "Active",
			EffectiveFrom = academicYearStart,
			Description = "Leave policy for leave management workflow tests",
			Rules =
			[
				new LeavePolicyRuleRequest
				{
					PaidType = "Paid",
					EntitlementMode = "Limited",
					AccrualPolicyType = "Yearly",
					LeaveCount = 12,
					AllowNegativeBalance = allowNegativePaidBalance,
					CarryForward = false,
					EncashmentAllowed = false,
					RequiresApproval = true
				},
				new LeavePolicyRuleRequest
				{
					PaidType = "Unpaid",
					EntitlementMode = "Unlimited",
					AccrualPolicyType = "Yearly",
					LeaveCount = null,
					CarryForward = false,
					EncashmentAllowed = false,
					RequiresApproval = unpaidRequiresApproval,
					AllowNegativeBalance = true
				}
			]
		};
		var policyResponse = await Client.PostAsJsonAsync(
			$"{LeavePoliciesUrl}?academicYearId={AcademicYearId}",
			policyRequest,
			JsonOptions);
		policyResponse.StatusCode.ShouldBe(HttpStatusCode.Created);
		var policy = await policyResponse.Content.ReadFromJsonAsync<LeavePolicyResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to create leave policy.");

		return policy;
	}

	private async Task AssignLeavePolicyOverrideAsync(Guid employeeId, Guid leavePolicyId, DateTime effectiveFrom)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<Volo.Abp.Uow.IUnitOfWorkManager>();
		var attendancePolicyRepository = scope.ServiceProvider.GetRequiredService<IRepository<AttendancePolicy, Guid>>();
		var payrollPolicyRepository = scope.ServiceProvider.GetRequiredService<IRepository<PayrollPolicy, Guid>>();
		var assignmentRepository = scope.ServiceProvider.GetRequiredService<IRepository<HrPolicyAssignment, Guid>>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new Volo.Abp.Uow.AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var attendanceQuery = await attendancePolicyRepository.GetQueryableAsync();
			var attendancePolicy = attendanceQuery.Single(x =>
				x.AcademicYearId == AcademicYearId &&
				x.Status == HrPolicyStatus.Active &&
				x.IsDefault);
			var payrollQuery = await payrollPolicyRepository.GetQueryableAsync();
			var payrollPolicy = payrollQuery.Single(x =>
				x.AcademicYearId == AcademicYearId &&
				x.Status == HrPolicyStatus.Active &&
				x.IsDefault);

			await assignmentRepository.InsertAsync(new HrPolicyAssignment(
				Guid.NewGuid(),
				tenantId,
				AcademicYearId,
				HrPolicyAssignmentTargetType.Employee,
				employeeId.ToString("D"),
				null,
				attendancePolicy.Id,
				payrollPolicy.Id,
				leavePolicyId,
				effectiveFrom.Date,
				null,
				true,
				priority: 100,
				assignmentReason: "Auto approval regression test"), autoSave: false);
			await uow.CompleteAsync();
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Marked_leave_is_filtered_before_staff_paging_and_attachment_access()
	{
		var search = $"ScopedLeave{Guid.NewGuid():N}";
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, search);
		var policy = await CreateLeavePolicyFixtureAsync("MarkedRead");
		var paidRule = policy.Rules.Single(rule => rule.PaidType == "Paid");
		var (start, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var date = FirstNonSunday(start);
		var legacy = await SeedPendingLeaveRequestAsync(employee.Id, policy.Id, paidRule.Id,
			LeavePaidType.Paid, date, search);
		var marked = await SeedPendingLeaveRequestAsync(employee.Id, policy.Id, paidRule.Id,
			LeavePaidType.Paid, date, search, LeaveShiftHalf.First, "%PDF-1.7"u8.ToArray());
		var query = $"academicYearId={AcademicYearId}&search={search}&pageSize=10";

		using var linked = CreateClientAs(employee.UserId!.Value);
		linked.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "HR.Dashboard.View");
		var list = await linked.GetFromJsonAsync<JsonElement>($"{BaseUrl}?{query}", JsonOptions);
		list.GetProperty("totalCount").GetInt32().ShouldBe(1);
		list.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(legacy);
		var calendar = await linked.GetFromJsonAsync<JsonElement>(
			$"{BaseUrl}/calendar?{query}&rangeStart={date:yyyy-MM-dd}&rangeEnd={date:yyyy-MM-dd}", JsonOptions);
		calendar.GetProperty("totalCount").GetInt32().ShouldBe(1);
		foreach (var route in new[] { "", "/attachment", "/attachment/download" })
		{
			(await Client.GetAsync($"{BaseUrl}/{marked}{route}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
			(await Client.GetAsync($"{BaseUrl}/my/{marked}{route}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		}

		using var verifiedAdmin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var adminList = await verifiedAdmin.GetFromJsonAsync<JsonElement>($"{BaseUrl}?{query}", JsonOptions);
		adminList.GetProperty("totalCount").GetInt32().ShouldBe(2);
		(await verifiedAdmin.GetAsync($"{BaseUrl}/{marked}/attachment/download")).StatusCode.ShouldBe(HttpStatusCode.OK);

		verifiedAdmin.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "staff");
		verifiedAdmin.DefaultRequestHeaders.Add(TestAuthHandler.TestEmailHeader, "scoped-reader@example.test");
		var scopedList = await verifiedAdmin.GetFromJsonAsync<JsonElement>($"{BaseUrl}?{query}", JsonOptions);
		scopedList.GetProperty("totalCount").GetInt32().ShouldBe(2);
		scopedList.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid())
			.ShouldBe(new[] { legacy, marked }, ignoreOrder: true);

		using var self = CreateClientAs(employee.UserId!.Value);
		var ownList = await self.GetFromJsonAsync<JsonElement>($"{BaseUrl}/my?{query}", JsonOptions);
		ownList.GetProperty("totalCount").GetInt32().ShouldBe(2);
		var detail = await self.GetFromJsonAsync<JsonElement>($"{BaseUrl}/my/{marked}", JsonOptions);
		detail.GetProperty("attachmentUrl").GetString().ShouldBe($"{BaseUrl}/my/{marked}/attachment");
		(await self.GetAsync($"{BaseUrl}/my/{marked}/attachment/download")).StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Shift_relative_leave_requires_review_again_when_the_school_zone_changes()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var (start, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"ShiftLeave{Guid.NewGuid():N}",
			dateOfJoining: start.AddDays(-1));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var policy = await CreateLeavePolicyFixtureAsync("ShiftLeave");
		await AssignLeavePolicyOverrideAsync(employee.Id, policy.Id, start);
		var date = DateOnly.FromDateTime(FirstNonSunday(start));
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		await SetShiftFixtureAsync("Asia/Kolkata", seedShift: true);
		try
		{
			using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
			var preview = (await admin.GetFromJsonAsync<LeaveHalfDayPreviewDto>(
				$"{BaseUrl}/half-day-preview?academicYearId={AcademicYearId}&date={date:yyyy-MM-dd}&shiftHalf=second&employeeId={employee.Id}", JsonOptions))!;
			preview.LeaveStart.ShouldBe("12:00:00");
			preview.ExpectedWorkEnd.ShouldBe("12:00:00");
			preview.SchoolTimeZoneId.ShouldBe("Asia/Kolkata");

			async Task<HttpResponseMessage> SubmitHalfDayAsync(DateOnly confirmedDate)
			{
				using var form = new MultipartFormDataContent();
				form.Add(new StringContent(employee.Id.ToString()), "forEmployeeId");
				form.Add(new StringContent("Unpaid"), "paidType");
				form.Add(new StringContent(date.ToString("yyyy-MM-dd")), "startDate");
				form.Add(new StringContent(date.ToString("yyyy-MM-dd")), "endDate");
				form.Add(new StringContent("true"), "halfDay");
				form.Add(new StringContent("Synthetic shift-relative leave"), "reason");
				form.Add(new StringContent(preview.ShiftHalf), "shiftHalf");
				form.Add(new StringContent(preview.LeaveStart), "confirmedLeaveStart");
				form.Add(new StringContent(preview.LeaveEnd), "confirmedLeaveEnd");
				form.Add(new StringContent(preview.ExpectedWorkStart), "confirmedExpectedWorkStart");
				form.Add(new StringContent(preview.ExpectedWorkEnd), "confirmedExpectedWorkEnd");
				form.Add(new StringContent(preview.SchoolTimeZoneId), "confirmedSchoolTimeZoneId");
				form.Add(new StringContent(confirmedDate.ToString("yyyy-MM-dd")), "confirmedDate");
				return await admin.PostAsync($"{BaseUrl}?academicYearId={AcademicYearId}", form);
			}

			using var mismatched = await SubmitHalfDayAsync(preview.Date.AddDays(-1));
			mismatched.StatusCode.ShouldBe(HttpStatusCode.Conflict, await mismatched.Content.ReadAsStringAsync());
			(await mismatched.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.LeaveHalfDayPreviewStale);
			using var create = await SubmitHalfDayAsync(preview.Date);
			create.StatusCode.ShouldBe(HttpStatusCode.Created, await create.Content.ReadAsStringAsync());
			var id = (await create.Content.ReadFromJsonAsync<LeaveRequestCreatedResponse>(JsonOptions))!.Id;

			await SetShiftFixtureAsync("Asia/Dubai");
			var oldConfirmation = ToConfirmation(preview);
			var stale = await admin.PatchAsJsonAsync($"{BaseUrl}/{id}/approve", oldConfirmation, JsonOptions);
			stale.StatusCode.ShouldBe(HttpStatusCode.Conflict, await stale.Content.ReadAsStringAsync());
			(await stale.Content.ReadAsStringAsync()).ShouldContain("HR:Leave:HalfDayPreviewStale");

			var refreshed = (await admin.GetFromJsonAsync<LeaveHalfDayPreviewDto>($"{BaseUrl}/{id}/half-day-preview", JsonOptions))!;
			refreshed.LeaveStart.ShouldBe(preview.LeaveStart);
			refreshed.SchoolTimeZoneId.ShouldBe("Asia/Dubai");
			var saved = await admin.PatchAsJsonAsync($"{BaseUrl}/{id}/approve", ToConfirmation(refreshed), JsonOptions);
			saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
			var details = (await admin.GetFromJsonAsync<LeaveRequestDetailsResponse>($"{BaseUrl}/{id}", JsonOptions))!;
			details.ApprovedLeaveStart.ShouldBe("12:00:00");
			details.ApprovedExpectedWorkStart.ShouldBe("07:00:00");
			details.ApprovedSchoolTimeZoneId.ShouldBe("Asia/Dubai");
			details.CanApprove.ShouldBeFalse();

			var attendance = await Client.PostAsJsonAsync("/api/hr/attendance/take-attendance/day/save", new
			{
				attendanceDate = date.ToString("yyyy-MM-dd"),
				entries = new[] { new { employeeId = employee.Id, statusWire = "ABSENT",
					inPunchEdit = new { operation = "clear" }, outPunchEdit = new { operation = "clear" } } }
			});
			attendance.StatusCode.ShouldBe(HttpStatusCode.OK, await attendance.Content.ReadAsStringAsync());
			await CheckRecordedAbsenceAsync();
			var cancelled = await admin.DeleteAsync($"{BaseUrl}/{id}");
			cancelled.StatusCode.ShouldBe(HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
			await CheckRecordedAbsenceAsync();

			async Task CheckRecordedAbsenceAsync()
			{
				var availability = await Client.GetFromJsonAsync<JsonElement>(
					$"/api/academics/timetable/teacher-availability?teacherId={employee.Id}&date={date:yyyy-MM-dd}&sourceType=Attendance", JsonOptions);
				var row = availability.GetProperty("items").EnumerateArray().Single();
				row.GetProperty("startTime").GetString().ShouldBe("07:00:00");
				row.GetProperty("endTime").GetString().ShouldBe("12:00:00");
				row.GetProperty("isFullDay").GetBoolean().ShouldBeFalse();
			}
		}
		finally
		{
			await SetShiftFixtureAsync(ShikshaMitraSettingDefinitionProvider.DefaultHrReportingTimeZone);
		}

		async Task SetShiftFixtureAsync(string zone, bool seedShift = false)
		{
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var settings = services.GetRequiredService<ISettingManager>();
			await settings.SetForTenantAsync(tenantId, ShikshaMitraSettingDefinitionProvider.HrReportingTimeZone, zone, forceToSet: true);
			if (seedShift)
			{
				var shift = new EmployeeWorkShift(Guid.NewGuid(), tenantId, $"Synthetic shift {Guid.NewGuid():N}", new(7, 0), new(17, 0));
				await services.GetRequiredService<IRepository<EmployeeWorkShift, Guid>>().InsertAsync(shift);
				await services.GetRequiredService<IRepository<EmployeeShiftAssignment, Guid>>()
					.InsertAsync(new EmployeeShiftAssignment(Guid.NewGuid(), employee.Id, shift, date));
			}
			await unit.CompleteAsync();
		}

		static LeaveApprovalRequestDto ToConfirmation(LeaveHalfDayPreviewDto preview) => new()
		{
			ShiftHalf = preview.ShiftHalf, ConfirmedDate = preview.Date, ConfirmedSchoolTimeZoneId = preview.SchoolTimeZoneId,
			ConfirmedLeaveStart = preview.LeaveStart, ConfirmedLeaveEnd = preview.LeaveEnd,
			ConfirmedExpectedWorkStart = preview.ExpectedWorkStart, ConfirmedExpectedWorkEnd = preview.ExpectedWorkEnd
		};
	}

	private async Task<Guid> SeedPendingLeaveRequestAsync(
		Guid employeeId,
		Guid leavePolicyId,
		Guid leavePolicyRuleId,
		LeavePaidType paidType,
		DateTime leaveDate,
		string reason,
		LeaveShiftHalf? shiftHalf = null,
		byte[]? attachment = null,
		DateTime? endDate = null)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var leaveRepository = scope.ServiceProvider.GetRequiredService<IRepository<EmployeeLeave, Guid>>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		{
			var from = new DateTimeOffset(DateTime.SpecifyKind(leaveDate, DateTimeKind.Utc));
			var to = new DateTimeOffset(DateTime.SpecifyKind(endDate ?? leaveDate, DateTimeKind.Utc));
			var leave = EmployeeLeave.Create(
				Guid.NewGuid(),
				tenantId,
				employeeId,
				leavePolicyId,
				leavePolicyRuleId,
				paidType,
				from,
				to,
				reason,
				halfDay: shiftHalf.HasValue,
				shiftHalf: shiftHalf);
			// Historical rows predate the aggregate's midnight normalization.
			if (from.TimeOfDay != TimeSpan.Zero || to.TimeOfDay != TimeSpan.Zero)
			{
				typeof(EmployeeLeave).GetProperty(nameof(EmployeeLeave.StartDate))!.SetValue(leave, from);
				typeof(EmployeeLeave).GetProperty(nameof(EmployeeLeave.EndDate))!.SetValue(leave, to);
			}
			leave.Attachment = attachment;

			var existingLeaves = await leaveRepository.GetListAsync();
			var nextPublicId = (existingLeaves.Select(x => (int?)x.PublicId).Max() ?? 0) + 1;
			typeof(EmployeeLeave)
				.GetProperty(nameof(EmployeeLeave.PublicId))!
				.SetValue(leave, nextPublicId);

			await leaveRepository.InsertAsync(leave, autoSave: true);
			return leave.Id;
		}
	}

	private async Task<(Guid[] DirectReportIds, Guid IndirectReportId, Guid UnrelatedEmployeeId)>
		SeedWideReportingHierarchyAsync(Guid managerId)
	{
		var directReportIds = new Guid[64];
		for (var index = 0; index < directReportIds.Length; index++)
		{
			directReportIds[index] = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, $"WideLeaveReport{index:D2}");
		}

		var indirectReportId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "WideLeaveIndirect");
		var unrelatedEmployeeId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "WideLeaveUnrelated");
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var employees = scope.ServiceProvider.GetRequiredService<IEmployeeRepository>();
		var unitOfWorkManager = scope.ServiceProvider.GetRequiredService<Volo.Abp.Uow.IUnitOfWorkManager>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var unit = unitOfWorkManager.Begin(new Volo.Abp.Uow.AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var reports = (await employees.GetListAsync(employee => Enumerable.Contains(directReportIds, employee.Id)))
				.OrderBy(employee => employee.EmployeeCode, StringComparer.Ordinal).ToList();
			foreach (var report in reports)
			{
				report.AssignReportingManager(managerId);
			}

			var indirectReport = await employees.GetAsync(indirectReportId);
			indirectReport.AssignReportingManager(reports[^1].Id);
			await employees.UpdateManyAsync(reports.Append(indirectReport), autoSave: true);
			await unit.CompleteAsync();
			return (reports.Select(report => report.Id).ToArray(), indirectReportId, unrelatedEmployeeId);
		}
	}

	private static DateTime FirstNonSunday(DateTime date)
	{
		var cursor = date.Date;
		while (cursor.DayOfWeek == DayOfWeek.Sunday)
		{
			cursor = cursor.AddDays(1);
		}

		return cursor;
	}

	private async Task<(DateTime StartDate, DateTime EndDate)> GetAcademicYearDateRangeAsync(Guid academicYearId)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var academicYearRepository = scope.ServiceProvider.GetRequiredService<IRepository<AcademicYear, Guid>>();

		using (currentTenant.Change(Guid.Parse(TestAuthHandler.TestTenantId)))
		{
			var academicYear = await academicYearRepository.GetAsync(academicYearId);
			return (academicYear.StartDate.Date, academicYear.EndDate.Date);
		}
	}

	#endregion
}
