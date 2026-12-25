using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.AttendanceAndLeaves.Import;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class AttendanceManualCorrectionApi_Tests(ShikshaMitraApiTestFactory factory) : AttendanceApiTestBase(factory)
{
	private const string DayUrl = "/api/hr/attendance/take-attendance/day";
	private const string RegisterUrl = "/api/hr/attendance/register";
	private static readonly DateOnly Date = SeededAttendanceCalendar.WorkingDay;

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task A_saved_mark_cannot_be_changed_by_hand_when_corrections_are_off()
	{
		var staff = await CreateStaffAsync(AttendanceCaptureMode.ManualStatus, allowed: false);
		(await ReadRowAsync(staff)).GetProperty("manualCorrectionBlocked").GetBoolean().ShouldBeFalse();
		await RequireSuccessAsync(SaveAsync(staff.Id, "PRESENT"));
		(await ReadRowAsync(staff)).GetProperty("manualCorrectionBlocked").GetBoolean().ShouldBeTrue();

		await SaveAsync(staff.Id, "ABSENT").ShouldRejectAsync(HRErrorCodes.AttendanceManualCorrectionNotAllowed, HttpStatusCode.Conflict);
		var adjusted = await AdjustAsync(staff.Id, "ABSENT");
		adjusted.SkippedCount.ShouldBe(1);
		adjusted.Rows.Single().ReasonCode.ShouldBe(HRErrorCodes.AttendanceManualCorrectionNotAllowed);
		var preview = await PreviewAsync(staff);
		preview.CanConfirm.ShouldBeFalse();
		preview.Rows.Single().Errors.ShouldContain(x => x.Contains("does not allow manual corrections"));

		// Saving the page again and adding a remark change no attendance fact.
		await RequireSuccessAsync(SaveAsync(staff.Id, "PRESENT"));
		await RequireSuccessAsync(SaveAsync(staff.Id, "PRESENT", "Came by the side gate"));
		var saved = await GetAttendanceAsync(staff.Id, Date);
		saved.StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);
		saved.Remarks.ShouldBe("Came by the side gate");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Device_staff_are_marked_only_by_the_device_when_corrections_are_off()
	{
		var staff = await CreateStaffAsync(AttendanceCaptureMode.Integrated, allowed: false);
		await EmployeeTestHelper.SetWorkShiftForTestAsync(Factory, staff.Id, Factory.SeededShiftId, Date);
		(await ReadRowAsync(staff)).GetProperty("manualCorrectionBlocked").GetBoolean().ShouldBeTrue();
		await SaveAsync(staff.Id, "PRESENT").ShouldRejectAsync(HRErrorCodes.AttendanceManualCorrectionNotAllowed, HttpStatusCode.Conflict);
		(await AdjustAsync(staff.Id, "PRESENT")).SkippedCount.ShouldBe(1);

		await SendDeviceMarkAsync(staff.Id, EmployeeAttendanceStatusType.Present);
		await SendDeviceMarkAsync(staff.Id, EmployeeAttendanceStatusType.FullDayLeave);
		(await GetAttendanceAsync(staff.Id, Date)).StatusType.ShouldBe(EmployeeAttendanceStatusType.FullDayLeave);
	}

	[Fact]
	public async Task Corrections_stay_possible_when_the_policy_allows_them()
	{
		var staff = await CreateStaffAsync(AttendanceCaptureMode.ManualStatus, allowed: true);
		await RequireSuccessAsync(SaveAsync(staff.Id, "PRESENT"));
		(await ReadRowAsync(staff)).GetProperty("manualCorrectionBlocked").GetBoolean().ShouldBeFalse();
		await RequireSuccessAsync(SaveAsync(staff.Id, "ABSENT"));
		(await GetAttendanceAsync(staff.Id, Date)).StatusType.ShouldBe(EmployeeAttendanceStatusType.FullDayLeave);
		(await AdjustAsync(staff.Id, "PRESENT")).UpdatedCount.ShouldBe(1);
	}

	private async Task<Employees.PersonalInfo.PersonalInfoResponse> CreateStaffAsync(AttendanceCaptureMode mode, bool allowed)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"Correction{Guid.NewGuid():N}",
			dateOfJoining: Date.AddDays(-5).ToDateTime(TimeOnly.MinValue));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		await AssignCapturePolicyAsync(employee.Id, Date, mode, manualCorrectionAllowed: allowed);
		return employee;
	}

	private Task<HttpResponseMessage> SaveAsync(Guid employeeId, string status, string? remarks = null) =>
		Client.PostAsJsonAsync($"{DayUrl}/save", new
		{
			attendanceDate = Date.ToString("yyyy-MM-dd"),
			entries = new[] { new { employeeId, statusWire = status, remarks } }
		}, JsonOptions);

	private async Task<AttendanceRegisterAdjustmentResult> AdjustAsync(Guid employeeId, string status)
	{
		using var response = await Client.PostAsJsonAsync($"{RegisterUrl}/adjust", new
		{
			employeeId, attendanceDate = Date.ToString("yyyy-MM-dd"), statusWire = status, reason = "Synthetic correction"
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<AttendanceRegisterAdjustmentResult>(JsonOptions))!;
	}

	private async Task<JsonElement> ReadRowAsync(Employees.PersonalInfo.PersonalInfoResponse staff)
	{
		var day = await Client.GetFromJsonAsync<JsonElement>($"{DayUrl}?attendanceDate={Date:yyyy-MM-dd}&search={staff.EmployeeCode}", JsonOptions);
		return Find(day)!.Value;

		JsonElement? Find(JsonElement node) => node.ValueKind switch
		{
			JsonValueKind.Object when node.TryGetProperty("manualCorrectionBlocked", out _) => node,
			JsonValueKind.Object => node.EnumerateObject().Select(x => Find(x.Value)).FirstOrDefault(x => x.HasValue),
			JsonValueKind.Array => node.EnumerateArray().Select(Find).FirstOrDefault(x => x.HasValue),
			_ => null
		};
	}

	private async Task<AttendanceImportPreviewResponseDto> PreviewAsync(Employees.PersonalInfo.PersonalInfoResponse staff)
	{
		using var upload = AttendanceImportApi_Tests.BuildCsvUpload(
			$"{Date:dd-MM-yyyy},{staff.EmployeeCode},,,FULL_DAY_LEAVE,Synthetic,{staff.FullName},{staff.MobileNo}");
		using var response = await Client.PostAsync("/api/attendance-import/preview", upload);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<AttendanceImportPreviewResponseDto>(JsonOptions))!;
	}

	private Task SendDeviceMarkAsync(Guid employeeId, EmployeeAttendanceStatusType status) => RequireSuccessAsync(
		Client.PostAsJsonAsync("/api/hr/attendance/integration-runs", new AttendanceIntegrationRunRequestDto
		{
			FileName = "device.json", IntegrationProvider = "gate", ExternalCorrelationId = Guid.NewGuid().ToString("N"),
			RunSource = AttendanceImportRunSource.Integration,
			Rows = [new()
			{
				EmployeeId = employeeId, AttendanceDate = $"{Date:yyyy-MM-dd}", Status = status,
				TimeIn = status == EmployeeAttendanceStatusType.Present ? $"{Date:yyyy-MM-dd}T09:00:00+05:30" : null,
				TimeOut = status == EmployeeAttendanceStatusType.Present ? $"{Date:yyyy-MM-dd}T18:00:00+05:30" : null
			}]
		}, JsonOptions));

	private static async Task RequireSuccessAsync(Task<HttpResponseMessage> request)
	{
		using var response = await request;
		response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
	}
}
