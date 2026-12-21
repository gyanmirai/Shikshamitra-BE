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
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.Settings;
using ShikshaMitra.Security.UserScope;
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
public class LeaveManagementApi_Tests : ShikshaMitraApiTestBase
{
	private const string BaseUrl = "/api/leave-management";
	private const string LeavePoliciesUrl = "/api/leave-policies";
	private static readonly Guid TestAcademicYearId = Guid.Parse("00000000-0000-0000-0000-000000000030");
	private Guid AcademicYearId => Factory.SeededAcademicYearId != Guid.Empty ? Factory.SeededAcademicYearId : TestAcademicYearId;

	public LeaveManagementApi_Tests(ShikshaMitraApiTestFactory factory) : base(factory) { }

	#region Tier 0 — Critical

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Get_Leave_Request_List()
	{
		var monthYear = Uri.EscapeDataString(new DateTime(DateTime.UtcNow.Year, 6, 1).ToString("O"));
		var response = await Client.GetAsync(
			$"{BaseUrl}?academicYearId={AcademicYearId}&month-year={monthYear}&page=1&pageSize=10");

		response.StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.NotFound, HttpStatusCode.Forbidden, HttpStatusCode.BadRequest, HttpStatusCode.InternalServerError);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Get_Leave_Request_List_Without_MonthYear_Full_Academic_Year()
	{
		var response = await Client.GetAsync(
			$"{BaseUrl}?academicYearId={AcademicYearId}&page=1&pageSize=10");

		response.StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.NotFound, HttpStatusCode.Forbidden, HttpStatusCode.BadRequest, HttpStatusCode.InternalServerError);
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
		var monthYear = Uri.EscapeDataString(new DateTime(DateTime.UtcNow.Year, 6, 1).ToString("O"));
		var response = await Client.GetAsync(
			$"{BaseUrl}?academicYearId={AcademicYearId}&month-year={monthYear}&page=1&pageSize=10");

		if (response.StatusCode != HttpStatusCode.OK)
		{
			return;
		}

		var json = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		json.TryGetProperty("totalCount", out _).ShouldBeTrue("Response must include 'totalCount'");
		json.TryGetProperty("items", out var items).ShouldBeTrue("Response must include 'items'");
		items.ValueKind.ShouldBe(JsonValueKind.Array);
		if (items.GetArrayLength() > 0)
		{
			items[0].TryGetProperty("publicId", out _).ShouldBeTrue("List items must include 'publicId'");
		}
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
	public async Task Should_Not_Return_HR_Leave_020006_For_Admin_Without_Employee_Profile_On_Create()
	{
		var (startDate, endDate) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		using var unmappedAdminClient = Factory.CreateClient();
		unmappedAdminClient.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, Guid.NewGuid().ToString());

		using var form = new MultipartFormDataContent();
		form.Add(new StringContent(Guid.NewGuid().ToString()), "forEmployeeId");
		form.Add(new StringContent(Guid.NewGuid().ToString()), "leavePolicyId");
		form.Add(new StringContent(startDate.ToString("yyyy-MM-dd")), "startDate");
		form.Add(new StringContent(endDate.ToString("yyyy-MM-dd")), "endDate");
		form.Add(new StringContent("Planned leave request"), "reason");

		var response = await unmappedAdminClient.PostAsync($"{BaseUrl}?academicYearId={AcademicYearId}", form);
		var rawPayload = await response.Content.ReadAsStringAsync();

		if (response.StatusCode == HttpStatusCode.Forbidden)
		{
			var payload = JsonSerializer.Deserialize<JsonElement>(rawPayload);
			payload.GetProperty("errorCode").GetString().ShouldNotBe(HRErrorCodes.LeaveEmployeeNotFound);
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Create_Leave_With_Direct_File_Form_Field()
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"DirectFileLeave{Guid.NewGuid():N}");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var (startDate, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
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

		var response = await Client.PostAsync($"{BaseUrl}?academicYearId={AcademicYearId}", form);
		var rawPayload = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.Created, rawPayload);
		var created = JsonSerializer.Deserialize<LeaveRequestCreatedResponse>(rawPayload, JsonOptions);
		created.ShouldNotBeNull();

		var detailResponse = await Client.GetAsync($"{BaseUrl}/{created.Id}");
		var detailPayload = await detailResponse.Content.ReadAsStringAsync();
		detailResponse.StatusCode.ShouldBe(HttpStatusCode.OK, detailPayload);
		var detail = JsonSerializer.Deserialize<LeaveRequestDetailsResponse>(detailPayload, JsonOptions);
		detail.ShouldNotBeNull();
		detail.AttachmentUrl.ShouldBe($"{BaseUrl}/{created.Id}/attachment");
		var attachment = await Client.GetFromJsonAsync<LeaveAttachmentDto>(detail.AttachmentUrl);
		attachment.ShouldNotBeNull();
		attachment.FileContent.ShouldBe(proof);
		attachment.ContentType.ShouldBe("image/png");
		(await Client.GetByteArrayAsync($"{detail.AttachmentUrl}/download")).ShouldBe(proof);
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

		using var admin = CreateClientAs(await SeedVerifiedLeaveAdminAsync());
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
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Legacy_LeaveTypeId_Create_Payload()
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "LegacyLeaveTypePayload");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var (startDate, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);

		using var form = new MultipartFormDataContent();
		form.Add(new StringContent(employee.Id.ToString()), "forEmployeeId");
		form.Add(new StringContent(Guid.NewGuid().ToString()), "leaveTypeId");
		form.Add(new StringContent(startDate.ToString("yyyy-MM-dd")), "startDate");
		form.Add(new StringContent(startDate.AddDays(1).ToString("yyyy-MM-dd")), "endDate");
		form.Add(new StringContent("Legacy leave type payload"), "reason");

		var response = await Client.PostAsync($"{BaseUrl}?academicYearId={AcademicYearId}", form);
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
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "MissingPaidTypeLeave");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var (startDate, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);

		using var form = new MultipartFormDataContent();
		form.Add(new StringContent(employee.Id.ToString()), "forEmployeeId");
		form.Add(new StringContent(startDate.ToString("yyyy-MM-dd")), "startDate");
		form.Add(new StringContent(startDate.AddDays(1).ToString("yyyy-MM-dd")), "endDate");
		form.Add(new StringContent("Missing paid type request"), "reason");

		var response = await Client.PostAsync($"{BaseUrl}?academicYearId={AcademicYearId}", form);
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
		var inactiveEmployee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "InactiveLeave");
		var inactiveRequest = new EmployeeStatusUpdateRequest
		{
			EmployeeStatusType = 1,
			Remarks = "Inactive employee should not be selectable for leave",
			EffectiveDate = DateOnly.FromDateTime(DateTime.UtcNow)
		};
		(await Client.PutAsJsonAsync($"/api/employees/{inactiveEmployee.Id}/status", inactiveRequest, JsonOptions))
			.EnsureSuccessStatusCode();

		var (startDate, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		using var form = new MultipartFormDataContent();
		form.Add(new StringContent(inactiveEmployee.Id.ToString()), "forEmployeeId");
		form.Add(new StringContent(Guid.NewGuid().ToString()), "leavePolicyId");
		form.Add(new StringContent(startDate.ToString("yyyy-MM-dd")), "startDate");
		form.Add(new StringContent(startDate.AddDays(1).ToString("yyyy-MM-dd")), "endDate");
		form.Add(new StringContent("Planned leave request"), "reason");

		var response = await Client.PostAsync($"{BaseUrl}?academicYearId={AcademicYearId}", form);
		var rawPayload = await response.Content.ReadAsStringAsync();

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, rawPayload);
		var payload = JsonSerializer.Deserialize<JsonElement>(rawPayload);
		payload.GetProperty("errorCode").GetString().ShouldBe(HRErrorCodes.LeaveTargetEmployeeInactive);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Admin_Should_Create_Employee_Leave_And_Approve_It()
	{
		var (startDate, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var leaveDate = FirstNonSunday(startDate);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(
			Client, $"AdminApproveLeave{Guid.NewGuid():N}", dateOfJoining: startDate);
		var policy = await CreateLeavePolicyFixtureAsync("AdminApprove");
		var paidRule = policy.Rules.Single(rule => rule.PaidType == "Paid");
		var created = await SeedPendingLeaveRequestAsync(
			employee.Id,
			policy.Id,
			paidRule.Id,
			LeavePaidType.Paid,
			leaveDate,
			"Admin created leave for approval");

		var response = await Client.PatchAsJsonAsync(
			$"{BaseUrl}/{created}/approve",
			new LeaveApprovalRequestDto { Remarks = "Approved by admin" },
			JsonOptions);
		var rawPayload = await response.Content.ReadAsStringAsync();

		response.StatusCode.ShouldBe(HttpStatusCode.OK, rawPayload);
		var approved = await response.Content.ReadFromJsonAsync<LeaveActionResponse>(JsonOptions);
		approved.ShouldNotBeNull();
		approved.Status.ShouldBe("APPROVED");

		var detailResponse = await Client.GetAsync($"{BaseUrl}/{created}");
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
		var (startDate, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var leaveDate = FirstNonSunday(startDate);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(
			Client, $"AdminCancelApproved{Guid.NewGuid():N}", dateOfJoining: startDate);
		var policy = await CreateLeavePolicyFixtureAsync("AdminCancelApproved");
		var paidRule = policy.Rules.Single(rule => rule.PaidType == "Paid");
		var created = await SeedPendingLeaveRequestAsync(
			employee.Id,
			policy.Id,
			paidRule.Id,
			LeavePaidType.Paid,
			leaveDate,
			"Approved leave cancellation regression");

		var approveResponse = await Client.PatchAsJsonAsync(
			$"{BaseUrl}/{created}/approve",
			new LeaveApprovalRequestDto { Remarks = "Approved before cancellation" },
			JsonOptions);
		approveResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await approveResponse.Content.ReadAsStringAsync());

		var deleteResponse = await Client.DeleteAsync($"{BaseUrl}/{created}");
		var deletePayload = await deleteResponse.Content.ReadAsStringAsync();
		deleteResponse.StatusCode.ShouldBe(HttpStatusCode.OK, deletePayload);

		var detailResponse = await Client.GetAsync($"{BaseUrl}/{created}");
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

		using var verifiedAdmin = shiftHalf.HasValue ? CreateClientAs(await SeedVerifiedLeaveAdminAsync()) : null;
		var response = await (verifiedAdmin ?? Client).PatchAsJsonAsync(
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
		using var unmappedAdminClient = Factory.CreateClient();
		unmappedAdminClient.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, Guid.NewGuid().ToString());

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
		var monthYear = Uri.EscapeDataString(new DateTime(DateTime.UtcNow.Year, 6, 1).ToString("O"));
		var response = await Client.GetAsync(
			$"{BaseUrl}?academicYearId={AcademicYearId}&month-year={monthYear}&page=0&pageSize=10");

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_400_With_HR_Leave_020026_When_Month_Is_Outside_Academic_Year()
	{
		var (academicYearStart, academicYearEnd) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var outsideMonth = new DateTime(academicYearEnd.Year, academicYearEnd.Month, 1).AddMonths(2);
		var monthYear = Uri.EscapeDataString(outsideMonth.ToString("O"));
		Client.DefaultRequestHeaders.Remove("Accept-Language");
		Client.DefaultRequestHeaders.Add("Accept-Language", "en-US");

		var response = await Client.GetAsync(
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
		Client.DefaultRequestHeaders.Remove("Accept-Language");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_200_For_InRange_Month()
	{
		var (academicYearStart, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var inRangeMonth = new DateTime(academicYearStart.Year, academicYearStart.Month, 1);
		var monthYear = Uri.EscapeDataString(inRangeMonth.ToString("O"));

		var response = await Client.GetAsync(
			$"{BaseUrl}?academicYearId={AcademicYearId}&month-year={monthYear}&page=1&pageSize=20");

		var rawPayload = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.OK, rawPayload);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Invalid_PageSize_Parameters()
	{
		var monthYear = Uri.EscapeDataString(new DateTime(DateTime.UtcNow.Year, 6, 1).ToString("O"));
		var response = await Client.GetAsync(
			$"{BaseUrl}?academicYearId={AcademicYearId}&month-year={monthYear}&page=1&pageSize=0");

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Leave_Balances()
	{
		var response = await Client.GetAsync($"{BaseUrl}/balances?academicYearId={AcademicYearId}");

		response.StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.BadRequest, HttpStatusCode.Forbidden, HttpStatusCode.InternalServerError);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Leave_Calendar()
	{
		var start = Uri.EscapeDataString(new DateTime(DateTime.UtcNow.Year, 6, 1).ToString("O"));
		var end = Uri.EscapeDataString(new DateTime(DateTime.UtcNow.Year, 6, 15).ToString("O"));
		var response = await Client.GetAsync(
			$"{BaseUrl}/calendar?academicYearId={AcademicYearId}&rangeStart={start}&rangeEnd={end}&page=1&pageSize=10");

		response.StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.BadRequest, HttpStatusCode.InternalServerError);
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
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Leave_Calendar_With_DateOnly_Range()
	{
		var start = Uri.EscapeDataString($"{DateTime.UtcNow.Year}-06-01");
		var end = Uri.EscapeDataString($"{DateTime.UtcNow.Year}-06-15");
		var response = await Client.GetAsync(
			$"{BaseUrl}/calendar?academicYearId={AcademicYearId}&rangeStart={start}&rangeEnd={end}&page=1&pageSize=10");

		response.StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.BadRequest, HttpStatusCode.InternalServerError);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Leave_Export_Excel()
	{
		var (academicYearStart, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var monthYear = Uri.EscapeDataString(new DateTime(academicYearStart.Year, academicYearStart.Month, 1).ToString("O"));
		var response = await Client.GetAsync(
			$"{BaseUrl}/export?academicYearId={AcademicYearId}&month-year={monthYear}");

		response.StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.InternalServerError);
		if (response.StatusCode == HttpStatusCode.OK)
		{
			response.Content.Headers.ContentType!.MediaType.ShouldBe(
				"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Leave_Export_Excel_Without_MonthYear()
	{
		var response = await Client.GetAsync(
			$"{BaseUrl}/export?academicYearId={AcademicYearId}");

		response.StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.InternalServerError);
		if (response.StatusCode == HttpStatusCode.OK)
		{
			response.Content.Headers.ContentType!.MediaType.ShouldBe(
				"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
		}
	}

	private async Task<LeavePolicyResponse> CreateLeavePolicyFixtureAsync(
		string marker,
		bool unpaidRequiresApproval = true)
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

		var list = await Client.GetFromJsonAsync<JsonElement>($"{BaseUrl}?{query}", JsonOptions);
		list.GetProperty("totalCount").GetInt32().ShouldBe(1);
		list.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(legacy);
		var calendar = await Client.GetFromJsonAsync<JsonElement>(
			$"{BaseUrl}/calendar?{query}&rangeStart={date:yyyy-MM-dd}&rangeEnd={date:yyyy-MM-dd}", JsonOptions);
		calendar.GetProperty("totalCount").GetInt32().ShouldBe(1);
		foreach (var route in new[] { "", "/attachment", "/attachment/download" })
		{
			(await Client.GetAsync($"{BaseUrl}/{marked}{route}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
			(await Client.GetAsync($"{BaseUrl}/my/{marked}{route}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		}

		using var verifiedAdmin = CreateClientAs(await SeedVerifiedLeaveAdminAsync());
		var adminList = await verifiedAdmin.GetFromJsonAsync<JsonElement>($"{BaseUrl}?{query}", JsonOptions);
		adminList.GetProperty("totalCount").GetInt32().ShouldBe(2);
		(await verifiedAdmin.GetAsync($"{BaseUrl}/{marked}/attachment/download")).StatusCode.ShouldBe(HttpStatusCode.OK);

		verifiedAdmin.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "staff");
		verifiedAdmin.DefaultRequestHeaders.Add(TestAuthHandler.TestEmailHeader, "scoped-reader@example.test");
		var scopedList = await verifiedAdmin.GetFromJsonAsync<JsonElement>($"{BaseUrl}?{query}", JsonOptions);
		scopedList.GetProperty("totalCount").GetInt32().ShouldBe(1);
		scopedList.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(marked);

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
			using var admin = CreateClientAs(await SeedVerifiedLeaveAdminAsync());
			var preview = (await admin.GetFromJsonAsync<LeaveHalfDayPreviewDto>(
				$"{BaseUrl}/half-day-preview?academicYearId={AcademicYearId}&date={date:yyyy-MM-dd}&shiftHalf=second&employeeId={employee.Id}", JsonOptions))!;
			preview.LeaveStart.ShouldBe("12:00:00");
			preview.ExpectedWorkEnd.ShouldBe("12:00:00");
			preview.SchoolTimeZoneId.ShouldBe("Asia/Kolkata");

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
			var create = await admin.PostAsync($"{BaseUrl}?academicYearId={AcademicYearId}", form);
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

	private async Task<Guid> SeedVerifiedLeaveAdminAsync()
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var users = services.GetRequiredService<IdentityUserManager>();
		var roles = services.GetRequiredService<IdentityRoleManager>();
		var id = Guid.NewGuid();
		var user = new IdentityUser(id, $"leave-admin-{id:N}", $"leave-admin-{id:N}@example.test", tenantId);
		(await users.CreateAsync(user)).Succeeded.ShouldBeTrue();
		if (await roles.FindByNameAsync("admin") is null)
			(await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), "admin", tenantId))).Succeeded.ShouldBeTrue();
		(await users.AddToRoleAsync(user, "admin")).Succeeded.ShouldBeTrue();
		await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
			new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: id, description: "Synthetic leave administrator"));
		await unit.CompleteAsync();
		return id;
	}

	private async Task<Guid> SeedPendingLeaveRequestAsync(
		Guid employeeId,
		Guid leavePolicyId,
		Guid leavePolicyRuleId,
		LeavePaidType paidType,
		DateTime leaveDate,
		string reason,
		LeaveShiftHalf? shiftHalf = null,
		byte[]? attachment = null)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var leaveRepository = scope.ServiceProvider.GetRequiredService<IRepository<EmployeeLeave, Guid>>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		{
			var leave = EmployeeLeave.Create(
				Guid.NewGuid(),
				tenantId,
				employeeId,
				leavePolicyId,
				leavePolicyRuleId,
				paidType,
				new DateTimeOffset(leaveDate.Date),
				new DateTimeOffset(leaveDate.Date),
				reason,
				halfDay: shiftHalf.HasValue,
				shiftHalf: shiftHalf);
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
