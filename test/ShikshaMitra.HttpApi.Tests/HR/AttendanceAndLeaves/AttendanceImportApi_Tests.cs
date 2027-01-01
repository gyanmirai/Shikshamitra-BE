using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Academic.Timetable.Substitutions;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.AttendanceAndLeaves.Import;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class AttendanceImportApi_Tests(ShikshaMitraApiTestFactory factory) : AttendanceApiTestBase(factory)
{
	private const string BaseUrl = "/api/attendance-import";
	private const string IntegrationRunsUrl = "/api/hr/attendance/integration-runs";

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Device_preserves_recorded_stage_and_rejects_unassigned_stages()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"DeviceStage{Guid.NewGuid():N}",
			dateOfJoining: new DateTime(2020, 4, 1));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var date = await SetUpCsvEmployeeScopeAsync(Guid.NewGuid(), employee.Id, Guid.NewGuid());
		await AssignCapturePolicyAsync(employee.Id, date, AttendanceCaptureMode.ManualStatus);
		Task<HttpResponseMessage> SubmitAsync(Guid? stage) => Client.PostAsJsonAsync(IntegrationRunsUrl,
			new AttendanceIntegrationRunRequestDto
			{
				FileName = "device-stage.json",
				ExternalCorrelationId = Guid.NewGuid().ToString("N"),
				RunSource = AttendanceImportRunSource.Integration,
				IntegrationProvider = "school-device",
				Rows = [new() { EmployeeId = employee.Id, AttendanceDate = $"{date:yyyy-MM-dd}",
					EducationMediumStageId = stage, Status = EmployeeAttendanceStatusType.Present }]
			}, JsonOptions);
		using var unassigned = await SubmitAsync(Guid.NewGuid());
		unassigned.IsSuccessStatusCode.ShouldBeFalse();
		(await unassigned.Content.ReadAsStringAsync()).ShouldContain("HR:Attendance:020306");
		using var created = await SubmitAsync(Factory.SeededMediumStageId);
		created.IsSuccessStatusCode.ShouldBeTrue(await created.Content.ReadAsStringAsync());
		using var replaced = await SubmitAsync(null);
		replaced.IsSuccessStatusCode.ShouldBeTrue(await replaced.Content.ReadAsStringAsync());
		(await GetAttendanceAsync(employee.Id, date)).EducationMediumStageId.ShouldBe(Factory.SeededMediumStageId);
		using var denied = await SubmitAsync(Guid.NewGuid());
		denied.IsSuccessStatusCode.ShouldBeFalse();
		(await denied.Content.ReadAsStringAsync()).ShouldContain("HR:Attendance:020306");
		(await GetAttendanceAsync(employee.Id, date)).EducationMediumStageId.ShouldBe(Factory.SeededMediumStageId);
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Device_retry_returns_original_receipt_without_replacing_a_later_correction()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var date = SeededAttendanceCalendar.WorkingDay;
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"DeviceRetry{Guid.NewGuid():N}",
			dateOfJoining: date.AddDays(-1).ToDateTime(TimeOnly.MinValue));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		await AssignCapturePolicyAsync(employee.Id, date, AttendanceCaptureMode.ManualStatus);
		var reference = Guid.NewGuid().ToString("N");
		var request = new AttendanceIntegrationRunRequestDto
		{
			FileName = "device.json", IntegrationProvider = "gate", ExternalCorrelationId = reference,
			Rows = [new() { EmployeeId = employee.Id, AttendanceDate = $"{date:yyyy-MM-dd}", Status = EmployeeAttendanceStatusType.Present }]
		};
		async Task<AttendanceIntegrationRunResponseDto> SubmitAsync()
		{
			using var response = await Client.PostAsJsonAsync(IntegrationRunsUrl, request, JsonOptions);
			response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
			return (await response.Content.ReadFromJsonAsync<AttendanceIntegrationRunResponseDto>(JsonOptions))!;
		}

		var original = await SubmitAsync();
		original.CreatedCount.ShouldBe(1);
		request.ExternalCorrelationId = Guid.NewGuid().ToString("N");
		request.Rows.Single().Status = EmployeeAttendanceStatusType.FullDayLeave;
		(await SubmitAsync()).ReplacedCount.ShouldBe(1);
		request.ExternalCorrelationId = reference;
		request.Rows.Single().Status = EmployeeAttendanceStatusType.Present;
		var retry = await SubmitAsync();
		(await GetAttendanceAsync(employee.Id, date)).StatusType.ShouldBe(EmployeeAttendanceStatusType.FullDayLeave);
		retry.BatchId.ShouldBe(original.BatchId);
		retry.CreatedCount.ShouldBe(1);
		retry.ReplacedCount.ShouldBe(0);

		request.Rows.Single().Remarks = "Different input";
		using var conflict = await Client.PostAsJsonAsync(IntegrationRunsUrl, request, JsonOptions);
		conflict.StatusCode.ShouldBe(HttpStatusCode.Conflict, await conflict.Content.ReadAsStringAsync());
		(await conflict.Content.ReadAsStringAsync()).ShouldContain("HR:Attendance:020319");
		request.ExternalCorrelationId = " ";
		using var missing = await Client.PostAsJsonAsync(IntegrationRunsUrl, request, JsonOptions);
		missing.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await GetAttendanceAsync(employee.Id, date)).StatusType.ShouldBe(EmployeeAttendanceStatusType.FullDayLeave);
	}

	[Fact]
	public async Task Csv_preview_uses_school_checkout_for_ordinary_early_exit_warning()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var date = SeededAttendanceCalendar.WorkingDay;
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"EarlyExitClock{Guid.NewGuid():N}",
			dateOfJoining: date.AddDays(-1).ToDateTime(TimeOnly.MinValue));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		await EmployeeTestHelper.SetWorkShiftForTestAsync(Factory, employee.Id, Factory.SeededShiftId, date);
		await AssignCapturePolicyAsync(employee.Id, date, AttendanceCaptureMode.ManualWithTime, earlyExitEnabled: true);
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var shift = await scope.ServiceProvider.GetRequiredService<IRepository<WorkShifts.EmployeeWorkShift, Guid>>()
			.GetAsync(Factory.SeededShiftId);
		await unit.CompleteAsync();
		unit.Dispose();

		var checkout = shift.EndTime.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
		var arrival = shift.StartTime.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
		var preview = await PreviewCsvAsync(Client, $"{date:dd-MM-yyyy},{employee.EmployeeCode},{arrival},{checkout},,Exact shift,,");
		preview.CanConfirm.ShouldBeTrue();
		preview.Rows.Single().Warnings.ShouldNotContain(warning => warning.Contains("Early exit", StringComparison.OrdinalIgnoreCase));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Integration_ordinary_policy_uses_school_arrival_and_canonical_elapsed_time(bool offsetlessArrival)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var date = SeededAttendanceCalendar.WorkingDay;
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"LateOffsetClock{Guid.NewGuid():N}",
			dateOfJoining: date.AddDays(-1).ToDateTime(TimeOnly.MinValue));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		await EmployeeTestHelper.SetWorkShiftForTestAsync(Factory, employee.Id, Factory.SeededShiftId, date);
		await AssignCapturePolicyAsync(employee.Id, date, AttendanceCaptureMode.ManualWithTime, penalizeLateArrival: true);
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var shift = await scope.ServiceProvider.GetRequiredService<IRepository<WorkShifts.EmployeeWorkShift, Guid>>()
			.GetAsync(Factory.SeededShiftId);
		await unit.CompleteAsync();
		unit.Dispose();

		var arrival = offsetlessArrival ? shift.StartTime : shift.StartTime.AddMinutes(10);
		using var response = await Client.PostAsJsonAsync(IntegrationRunsUrl, new AttendanceIntegrationRunRequestDto
		{
			ExternalCorrelationId = Guid.NewGuid().ToString("N"),
			FileName = $"offset-late-policy-{Guid.NewGuid():N}.json",
			Rows = [new AttendanceIntegrationRunRowDto
			{
				EmployeeId = employee.Id,
				AttendanceDate = $"{date:yyyy-MM-dd}",
				TimeIn = $"{date:yyyy-MM-dd}T{arrival:HH:mm:ss}{(offsetlessArrival ? "" : "+05:30")}",
				TimeOut = $"{date:yyyy-MM-dd}T{shift.EndTime:HH:mm:ss}+05:30",
				Status = EmployeeAttendanceStatusType.Present
			}]
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var row = await GetAttendanceAsync(employee.Id, date);
		row.SchoolLocalTimeIn.ShouldBe(arrival);
		row.StatusType.ShouldBe(offsetlessArrival ? EmployeeAttendanceStatusType.Present : EmployeeAttendanceStatusType.FullDayLeave);
	}

	[Theory]
	[InlineData(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_BiometricAttendance.View)]
	[InlineData(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_BiometricAttendance.Add)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Integration_Run_Requires_Import_Add_Permission_And_School_Wide_Scope(string permission)
	{
		using var client = permission == ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_BiometricAttendance.View
			? Factory.CreateClient()
			: CreateClientAs(Guid.NewGuid());
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, permission);
		using var response = await client.PostAsJsonAsync(IntegrationRunsUrl, new AttendanceIntegrationRunRequestDto
		{
			ExternalCorrelationId = Guid.NewGuid().ToString("N"),
			FileName = "permission-test.json",
			Rows = [new AttendanceIntegrationRunRowDto { EmployeeId = Guid.NewGuid(), AttendanceDate = "2026-04-12" }]
		}, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Csv_Preview_Requires_Employee_Scope()
	{
		using var caller = CreateClientAs(Guid.NewGuid());
		caller.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_BiometricAttendance.Add);
		using var csv = BuildCsvUpload("11-04-2026,UNKNOWN,,,FullDayLeave,Scope check,,");
		using var response = await caller.PostAsync($"{BaseUrl}/preview", csv);

		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Csv_Import_Excludes_Unassigned_Employees_And_Rejects_Revoked_Assignments()
	{
		var allowed = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"CsvScoped{Guid.NewGuid():N}", dateOfJoining: new DateTime(2025, 4, 1));
		var denied = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"CsvUnassigned{Guid.NewGuid():N}", dateOfJoining: new DateTime(2025, 4, 1));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, allowed.Id);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, denied.Id);
		var callerId = Guid.NewGuid();
		var date = await SetUpCsvEmployeeScopeAsync(callerId, allowed.Id, denied.Id);
		using var caller = CreateClientAs(callerId);
		caller.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Teacher");
		caller.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_BiometricAttendance.Add);
		var allowedRow = $"{date:dd-MM-yyyy},{allowed.EmployeeCode},,,FullDayLeave,Original attendance,,";
		var deniedRow = $"{date:dd-MM-yyyy},{denied.EmployeeCode},,,FullDayLeave,Out of scope,,";
		var preview = await PreviewCsvAsync(caller, allowedRow + Environment.NewLine + deniedRow);
		preview.Summary.ValidRows.ShouldBe(1);
		preview.Rows[1].Errors.ShouldContain("Staff Code was not found.");
		using var confirmed = await caller.PostAsJsonAsync($"{BaseUrl}/confirm",
			new AttendanceImportConfirmRequestDto { PreviewToken = preview.PreviewToken! }, JsonOptions);
		confirmed.StatusCode.ShouldBe(HttpStatusCode.OK, await confirmed.Content.ReadAsStringAsync());
		(await GetAttendanceAsync(allowed.Id, date)).EducationMediumStageId.ShouldBe(Factory.SeededMediumStageId);

		var retry = await PreviewCsvAsync(caller, allowedRow.Replace("Original attendance", "Changed attendance", StringComparison.Ordinal));
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId)))
		using (var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin())
		{
			await scope.ServiceProvider.GetRequiredService<IRepository<EmployeeOrganizationAssignment, Guid>>()
				.DeleteAsync(x => x.EmployeeId == allowed.Id);
			await uow.CompleteAsync();
		}

		using var rejected = await caller.PostAsJsonAsync($"{BaseUrl}/confirm",
			new AttendanceImportConfirmRequestDto { PreviewToken = retry.PreviewToken! }, JsonOptions);
		rejected.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await rejected.Content.ReadAsStringAsync());
		(await GetAttendanceAsync(allowed.Id, date)).Remarks.ShouldBe("Original attendance");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Automated_runs_must_limit_whole_batch_actions_to_authorized_staff()
	{
		const string runs = "/api/hr/attendance/automated-runs";
		var allowed = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"LogScoped{Guid.NewGuid():N}");
		var denied = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"LogUnassigned{Guid.NewGuid():N}");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, allowed.Id);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, denied.Id);
		var callerId = Guid.NewGuid();
		var date = await SetUpCsvEmployeeScopeAsync(callerId, allowed.Id, denied.Id);
		using var caller = CreateClientAs(callerId);
		caller.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Teacher");
		caller.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, string.Join(",",
			ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_BiometricAttendance.View,
			ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_BiometricAttendance.Add));

		var allowedRow = $"{date:dd-MM-yyyy},{allowed.EmployeeCode},,,FullDayLeave,Allowed,,";
		var deniedRow = $"{date:dd-MM-yyyy},{denied.EmployeeCode},,,Invalid,Outside scope,,";
		using var mixedUpload = BuildCsvUpload(allowedRow + Environment.NewLine + deniedRow);
		var fileName = mixedUpload.Single().Headers.ContentDisposition!.FileName!.Trim('"');
		using var response = await Client.PostAsync($"{BaseUrl}/preview", mixedUpload);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var list = await caller.GetFromJsonAsync<PagedResultDto<AttendanceImportLogListItemDto>>(
			$"{runs}?search={fileName}", JsonOptions);
		var batch = list!.Items.Single();
		batch.HasFullBatchScope.ShouldBeFalse();
		batch.CanDownloadFile.ShouldBeFalse();
		var path = $"{runs}/{batch.Id}";
		var mixed = await caller.GetFromJsonAsync<AttendanceImportLogDetailDto>(path, JsonOptions);
		mixed!.HasFullBatchScope.ShouldBeFalse();
		mixed.ErrorsSummary.ShouldBeEmpty();
		var admin = await Client.GetFromJsonAsync<AttendanceImportLogDetailDto>(path, JsonOptions);
		admin!.HasFullBatchScope.ShouldBeTrue();
		admin.CanDownloadFile.ShouldBeTrue();
		admin.ErrorsSummary.ShouldNotBeEmpty();
		var rows = await caller.GetFromJsonAsync<PagedResultDto<AttendanceImportRowDto>>($"{path}/rows", JsonOptions);
		rows!.TotalCount.ShouldBe(1);
		rows.Items.Single().EmployeeId.ShouldBe(allowed.Id);
		using var file = await caller.GetAsync($"{path}/download-file");
		using var errors = await caller.GetAsync($"{path}/download-error-report");
		using var locked = await caller.PostAsync($"{path}/lock", null);
		using var unlocked = await caller.DeleteAsync($"{path}/lock");
		new[] { file, errors, locked, unlocked }.Select(x => x.StatusCode)
			.ShouldBe(Enumerable.Repeat(HttpStatusCode.Forbidden, 4));

		using var ownUpload = BuildCsvUpload(allowedRow);
		var ownFileName = ownUpload.Single().Headers.ContentDisposition!.FileName!.Trim('"');
		using var ownPreview = await Client.PostAsync($"{BaseUrl}/preview", ownUpload);
		ownPreview.StatusCode.ShouldBe(HttpStatusCode.OK);
		var ownList = await caller.GetFromJsonAsync<PagedResultDto<AttendanceImportLogListItemDto>>(
			$"{runs}?search={ownFileName}", JsonOptions);
		var own = ownList!.Items.Single();
		own.HasFullBatchScope.ShouldBeTrue();
		own.CanDownloadFile.ShouldBeFalse();
		using var raw = await caller.GetAsync($"{runs}/{own.Id}/download-file");
		raw.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var ownLock = await caller.PostAsync($"{runs}/{own.Id}/lock", null);
		ownLock.StatusCode.ShouldBe(HttpStatusCode.NoContent);
		using var ownUnlock = await caller.DeleteAsync($"{runs}/{own.Id}/lock");
		ownUnlock.StatusCode.ShouldBe(HttpStatusCode.NoContent);

		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using (var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin())
		{
			await services.GetRequiredService<IRepository<EmployeeOrganizationAssignment, Guid>>()
				.DeleteAsync(x => x.EmployeeId == allowed.Id);
			await uow.CompleteAsync();
		}

		var revoked = await caller.GetFromJsonAsync<PagedResultDto<AttendanceImportLogListItemDto>>(
			$"{runs}?search={fileName}", JsonOptions);
		revoked!.TotalCount.ShouldBe(0);
		using var hidden = await caller.GetAsync(path);
		hidden.StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	private async Task<DateOnly> SetUpCsvEmployeeScopeAsync(Guid callerId, Guid allowed, Guid denied)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin();
		var academicYear = await services.GetRequiredService<IAcademicYearRepository>().GetAsync(Factory.SeededAcademicYearId);
		var assignments = services.GetRequiredService<IRepository<EmployeeOrganizationAssignment, Guid>>();
		await assignments.DeleteAsync(x => x.EmployeeId == denied, autoSave: true);
		if (!await assignments.AnyAsync(x => x.EmployeeId == allowed && x.EducationMediumStageId == Factory.SeededMediumStageId))
		{
			await assignments.InsertAsync(new EmployeeOrganizationAssignment(Guid.NewGuid(), tenantId, allowed, Factory.SeededMediumStageId));
		}
		await services.GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(
			new IdentityUser(callerId, $"csv-operator-{callerId:N}", $"{callerId:N}@example.invalid", tenantId));
		await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
			new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: callerId, educationMediumStageId: Factory.SeededMediumStageId));
		await uow.CompleteAsync();
		return DateOnly.FromDateTime(academicYear.StartDate).AddDays(5);
	}

	private async Task<AttendanceImportPreviewResponseDto> PreviewCsvAsync(HttpClient caller, string rows)
	{
		using var upload = BuildCsvUpload(rows);
		using var response = await caller.PostAsync($"{BaseUrl}/preview", upload);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var preview = await response.Content.ReadFromJsonAsync<AttendanceImportPreviewResponseDto>(JsonOptions);
		preview.ShouldNotBeNull();
		preview.PreviewToken.ShouldNotBeNullOrWhiteSpace();
		return preview;
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Preview_Csv_Import()
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "ImportPreview", dateOfJoining: new DateTime(2026, 4, 1));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		await EmployeeTestHelper.SetWorkShiftForTestAsync(Factory, employee.Id, EmployeeTestHelper.DefaultShiftId, new DateOnly(2026, 4, 11));
		using var content = BuildCsvUpload($"11-04-2026,{employee.EmployeeCode},09:00 AM,05:30 PM,,Regular shift,{employee.FullName},{employee.MobileNo}");

		var response = await Client.PostAsync($"{BaseUrl}/preview", content);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<AttendanceImportPreviewResponseDto>(JsonOptions);
		body.ShouldNotBeNull();
		body.CanConfirm.ShouldBeTrue($"CSV preview errors: {string.Join(", ", body.Rows.SelectMany(x => x.Errors))}");
		body.PreviewToken.ShouldNotBeNullOrWhiteSpace();
		body.Rows.Count.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Csv_Import_Should_Strip_Raw_Punches_For_Manual_Status_Policy()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var attendanceDate = new DateOnly(2026, 4, 11);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"ManualCsv{Guid.NewGuid():N}", dateOfJoining: new DateTime(2025, 4, 1));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		await AssignCapturePolicyAsync(employee.Id, attendanceDate, AttendanceCaptureMode.ManualStatus);
		using var previewContent = BuildCsvUpload($"11-04-2026,{employee.EmployeeCode},09:00 AM,09:30 AM,,Short raw punch,{employee.FullName},{employee.MobileNo}");

		var previewResponse = await Client.PostAsync($"{BaseUrl}/preview", previewContent);
		previewResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var preview = await previewResponse.Content.ReadFromJsonAsync<AttendanceImportPreviewResponseDto>(JsonOptions);
		preview.ShouldNotBeNull();
		preview.CanConfirm.ShouldBeTrue(await previewResponse.Content.ReadAsStringAsync());
		preview.Rows.Single().Status.ShouldBe(nameof(EmployeeAttendanceStatusType.Present));

		var confirmResponse = await Client.PostAsJsonAsync($"{BaseUrl}/confirm", new AttendanceImportConfirmRequestDto
		{
			PreviewToken = preview.PreviewToken!
		}, JsonOptions);
		confirmResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var attendance = await GetAttendanceAsync(employee.Id, attendanceDate);
		attendance.TimeIn.ShouldBeNull();
		attendance.TimeOut.ShouldBeNull();
		attendance.StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);
		attendance.Source.ShouldBe(AttendanceRecordSource.CsvImport);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Integration_respects_a_locked_attendance_day()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var date = new DateOnly(2026, 5, 19);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "ImportBoundary", dateOfJoining: new DateTime(2026, 4, 1));
		await AssignCapturePolicyAsync(employee.Id, date, AttendanceCaptureMode.ManualStatus);
		using var scope = Factory.Services.CreateScope();
		var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
		using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
		var locks = scope.ServiceProvider.GetRequiredService<IRepository<StaffAttendanceDayLock, Guid>>();
		var day = new StaffAttendanceDayLock(Guid.NewGuid(), tenant, date, Guid.NewGuid(), DateTime.UtcNow);
		await locks.InsertAsync(day, true);
		try
		{
			using var response = await Client.PostAsJsonAsync(IntegrationRunsUrl, new AttendanceIntegrationRunRequestDto
			{
				ExternalCorrelationId = Guid.NewGuid().ToString("N"),
				FileName = $"attendance-{Guid.NewGuid():N}.json", RunSource = AttendanceImportRunSource.Integration,
				IntegrationProvider = "regression-test",
				Rows = [new() { EmployeeId = employee.Id, AttendanceDate = "2026-05-19", Status = EmployeeAttendanceStatusType.Present }]
			}, JsonOptions);
			response.IsSuccessStatusCode.ShouldBeFalse();
			(await response.Content.ReadAsStringAsync()).ShouldContain("HR:Attendance:020304");
		}
		finally { await locks.DeleteAsync(day, true); }
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Integration_Run_Should_Strip_Raw_Punches_For_Manual_Status_Policy()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var attendanceDate = new DateOnly(2026, 4, 12);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"ManualIntegration{Guid.NewGuid():N}", dateOfJoining: new DateTime(2025, 4, 1));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		await AssignCapturePolicyAsync(employee.Id, attendanceDate, AttendanceCaptureMode.ManualStatus);

		var response = await Client.PostAsJsonAsync(IntegrationRunsUrl, new AttendanceIntegrationRunRequestDto
		{
			ExternalCorrelationId = Guid.NewGuid().ToString("N"),
			FileName = $"integration-{Guid.NewGuid():N}.json",
			RunSource = AttendanceImportRunSource.Integration,
			IntegrationProvider = "regression-test",
			Rows =
			[
				new AttendanceIntegrationRunRowDto
				{
					EmployeeId = employee.Id,
					AttendanceDate = "2026-04-12",
					TimeIn = "2026-04-12T09:00:00Z",
					TimeOut = "2026-04-12T17:30:00Z",
					Status = EmployeeAttendanceStatusType.Present,
					Remarks = "Integration raw punch"
				}
			]
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var attendance = await GetAttendanceAsync(employee.Id, attendanceDate);
		attendance.TimeIn.ShouldBeNull();
		attendance.TimeOut.ShouldBeNull();
		attendance.Source.ShouldBe(AttendanceRecordSource.Integration);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Integration_Run_Should_Store_TimeOnly_Punches_On_Selected_Attendance_Date()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var attendanceDate = new DateOnly(2026, 4, 13);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"IntegrationTimeOnly{Guid.NewGuid():N}", dateOfJoining: new DateTime(2025, 4, 1));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		await EmployeeTestHelper.SetWorkShiftForTestAsync(Factory, employee.Id, EmployeeTestHelper.DefaultShiftId, attendanceDate);

		var response = await Client.PostAsJsonAsync(IntegrationRunsUrl, new AttendanceIntegrationRunRequestDto
		{
			ExternalCorrelationId = Guid.NewGuid().ToString("N"),
			FileName = $"integration-time-only-{Guid.NewGuid():N}.json",
			RunSource = AttendanceImportRunSource.Integration,
			IntegrationProvider = "regression-test",
			Rows =
			[
				new AttendanceIntegrationRunRowDto
				{
					EmployeeId = employee.Id,
					AttendanceDate = "2026-04-13",
					TimeIn = "09:00:00",
					TimeOut = "17:30:00",
					Status = EmployeeAttendanceStatusType.Present,
					Remarks = "Integration time-only punch"
				}
			]
		}, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var attendance = await GetAttendanceAsync(employee.Id, attendanceDate);
		DateOnly.FromDateTime(attendance.TimeIn!.Value.DateTime).ShouldBe(attendanceDate);
		DateOnly.FromDateTime(attendance.TimeOut!.Value.DateTime).ShouldBe(attendanceDate);
		attendance.TimeIn.Value.TimeOfDay.ShouldBe(new TimeSpan(9, 0, 0));
		attendance.TimeOut.Value.TimeOfDay.ShouldBe(new TimeSpan(17, 30, 0));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Integration_Run_Should_Require_DateTime_Punches_To_Match_School_Date(bool matchesDate)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var attendanceDate = new DateOnly(2026, 4, 14);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"IntegrationNormalize{Guid.NewGuid():N}", dateOfJoining: new DateTime(2025, 4, 1));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		await EmployeeTestHelper.SetWorkShiftForTestAsync(Factory, employee.Id, EmployeeTestHelper.DefaultShiftId, attendanceDate);

		var response = await Client.PostAsJsonAsync(IntegrationRunsUrl, new AttendanceIntegrationRunRequestDto
		{
			ExternalCorrelationId = Guid.NewGuid().ToString("N"),
			FileName = $"integration-normalize-{Guid.NewGuid():N}.json",
			RunSource = AttendanceImportRunSource.Integration,
			IntegrationProvider = "regression-test",
			Rows =
			[
				new AttendanceIntegrationRunRowDto
				{
					EmployeeId = employee.Id,
					AttendanceDate = "2026-04-14",
					TimeIn = matchesDate ? "2026-04-14T03:45:00Z" : "2026-04-20T03:45:00Z",
					TimeOut = matchesDate ? "2026-04-14T12:15:00Z" : "2026-04-20T12:15:00Z",
					Status = EmployeeAttendanceStatusType.Present,
					Remarks = "Verify integration school date"
				}
			]
		}, JsonOptions);

		if (!matchesDate)
		{
			response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
			(await response.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.AttendancePunchEditInvalid);
			return;
		}
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var attendance = await GetAttendanceAsync(employee.Id, attendanceDate);
		attendance.SchoolLocalTimeIn.ShouldBe(new TimeOnly(9, 15));
		attendance.SchoolLocalTimeOut.ShouldBe(new TimeOnly(17, 45));
		attendance.ResolvedPunchInUtc.ShouldBe(new DateTimeOffset(2026, 4, 14, 3, 45, 0, TimeSpan.Zero));
		attendance.ResolvedPunchOutUtc.ShouldBe(new DateTimeOffset(2026, 4, 14, 12, 15, 0, TimeSpan.Zero));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Integration_Run_Should_Reject_Timestamp_AttendanceDate()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"IntegrationTimestamp{Guid.NewGuid():N}", dateOfJoining: new DateTime(2025, 4, 1));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);

		var response = await Client.PostAsJsonAsync(IntegrationRunsUrl, new AttendanceIntegrationRunRequestDto
		{
			ExternalCorrelationId = Guid.NewGuid().ToString("N"),
			FileName = $"integration-timestamp-{Guid.NewGuid():N}.json",
			RunSource = AttendanceImportRunSource.Integration,
			IntegrationProvider = "regression-test",
			Rows =
			[
				new AttendanceIntegrationRunRowDto
				{
					EmployeeId = employee.Id,
					AttendanceDate = "2026-04-15T22:15:34-07:00",
					TimeIn = "09:00:00",
					TimeOut = "17:30:00",
					Status = EmployeeAttendanceStatusType.Present
				}
			]
		}, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var payload = await response.Content.ReadAsStringAsync();
		payload.ShouldContain(HRErrorCodes.AttendanceInvalidDateFormat);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Confirm_Imported_Attendance()
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "ImportConfirm", dateOfJoining: new DateTime(2026, 4, 1));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		using var previewContent = BuildCsvUpload($"11-04-2026,{employee.EmployeeCode},,,FullDayLeave,Approved leave,{employee.FullName},{employee.MobileNo}");
		var previewResponse = await Client.PostAsync($"{BaseUrl}/preview", previewContent);
		previewResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var preview = await previewResponse.Content.ReadFromJsonAsync<AttendanceImportPreviewResponseDto>(JsonOptions);
		preview.ShouldNotBeNull();
		preview.CanConfirm.ShouldBeTrue($"CSV preview errors: {string.Join(", ", preview.Rows.SelectMany(x => x.Errors))}");

		var confirmResponse = await Client.PostAsJsonAsync($"{BaseUrl}/confirm", new AttendanceImportConfirmRequestDto
		{
			PreviewToken = preview.PreviewToken!
		}, JsonOptions);

		confirmResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var confirm = await confirmResponse.Content.ReadFromJsonAsync<AttendanceImportConfirmResponseDto>(JsonOptions);
		confirm.ShouldNotBeNull();
		confirm.ProcessedRows.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Preview_Should_Reject_Timestamp_AttendanceDate_String()
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"ImportTimestamp{Guid.NewGuid():N}", dateOfJoining: new DateTime(2025, 4, 1));
		using var content = BuildCsvUpload($"2026-04-16T22:15:34-07:00,{employee.EmployeeCode},09:00 AM,05:30 PM,,Timestamp date,{employee.FullName},{employee.MobileNo}");

		var response = await Client.PostAsync($"{BaseUrl}/preview", content);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<AttendanceImportPreviewResponseDto>(JsonOptions);
		body.ShouldNotBeNull();
		body.CanConfirm.ShouldBeFalse();
		body.Rows.Single().Errors.ShouldContain(x => x.Contains("date-only", StringComparison.OrdinalIgnoreCase));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Download_Template()
	{
		var response = await Client.GetAsync($"{BaseUrl}/template");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		response.Content.Headers.ContentType.ShouldNotBeNull();
		response.Content.Headers.ContentType.MediaType.ShouldBe("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_Forbidden_For_Preview_When_Anonymous()
	{
		using var anonymousClient = CreateAnonymousClient();
		using var content = BuildCsvUpload("11-04-2026,EMP0001,09:00 AM,05:30 PM,,Regular shift,John Doe,9876543210");

		var response = await anonymousClient.PostAsync($"{BaseUrl}/preview", content);

		response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_Error_For_Malformed_File(bool excessiveEntries)
	{
		using var content = new MultipartFormDataContent();
		var bytes = Encoding.UTF8.GetBytes("not-an-excel-file");
		if (excessiveEntries)
		{
			using var template = await Client.GetAsync($"{BaseUrl}/template");
			template.EnsureSuccessStatusCode();
			using var workbook = new MemoryStream();
			workbook.Write(await template.Content.ReadAsByteArrayAsync());
			workbook.Position = 0;
			using (var archive = new ZipArchive(workbook, ZipArchiveMode.Update, leaveOpen: true))
			{
				for (var index = 0; index < 513; index++) archive.CreateEntry($"customXml/item{index}.xml");
			}
			bytes = workbook.ToArray();
		}
		var file = new ByteArrayContent(bytes);
		file.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
		var fileName = $"broken-{Guid.NewGuid():N}.xlsx";
		content.Add(file, "File", fileName);

		var response = await Client.PostAsync($"{BaseUrl}/preview", content);

		await response.ShouldRejectAsync("HR:Leave:020203");
		var result = await Client.GetFromJsonAsync<PagedResultDto<AttendanceImportLogListItemDto>>(
			$"/api/payroll/attendance-imports?search={fileName}", JsonOptions);
		result!.TotalCount.ShouldBe(0);
	}

	[Fact]
	public async Task File_confirmation_creates_and_clears_attendance_owned_timetable_blocks()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var day = SeededAttendanceCalendar.WorkingDay;
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"FileCalendar{Guid.NewGuid():N}",
			dateOfJoining: day.AddDays(-1).ToDateTime(TimeOnly.MinValue));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		await EmployeeTestHelper.SetWorkShiftForTestAsync(Factory, employee.Id, Factory.SeededShiftId, day);
		await AssignCapturePolicyAsync(employee.Id, day, AttendanceCaptureMode.ManualStatus);

		async Task ApplyAsync(string status, int expectedBlocks)
		{
			var values = status == "Present" ? "09:00 AM,05:00 PM," : ",,FullDayLeave";
			var preview = await PreviewCsvAsync(Client, $"{day:dd-MM-yyyy},{employee.EmployeeCode},{values},File,,");
			using var response = await Client.PostAsJsonAsync($"{BaseUrl}/confirm",
				new AttendanceImportConfirmRequestDto { PreviewToken = preview.PreviewToken! }, JsonOptions);
			response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
			var mark = await GetAttendanceAsync(employee.Id, day);
			mark.StatusType.ToString().ShouldBe(status);
			using var scope = Factory.Services.CreateScope();
			using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var storage = scope.ServiceProvider.GetRequiredService<IRepository<TeacherAvailability, Guid>>();
			var blocks = await storage.GetListAsync(x => x.TeacherId == employee.Id && !x.IsCancelled &&
				x.SourceType == TeacherAvailabilitySource.Attendance && x.SourceEntityId == mark.Id);
			blocks.Count.ShouldBe(expectedBlocks);
			await unit.CompleteAsync();
		}

		await ApplyAsync("FullDayLeave", 1);
		await ApplyAsync("Present", 0);
	}

	internal static MultipartFormDataContent BuildCsvUpload(string row)
	{
		var content = new MultipartFormDataContent();
		var csv = string.Join(Environment.NewLine,
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			row);
		var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
		file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
		content.Add(file, "File", $"attendance-{Guid.NewGuid():N}.csv");
		return content;
	}
}
