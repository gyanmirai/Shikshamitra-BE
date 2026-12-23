using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Import;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationMediums;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class AttendanceImportLogsApi_Tests : ShikshaMitraApiTestBase
{
	private const string AttendanceImportUrl = "/api/attendance-import";
	private const string PayrollImportLogsUrl = "/api/payroll/attendance-imports";
	private const string HrAutomatedRunsUrl = "/api/hr/attendance/automated-runs";
	private static readonly DateOnly ImportDate = new(2026, 4, 11);

	public AttendanceImportLogsApi_Tests(ShikshaMitraApiTestFactory factory) : base(factory) { }

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Integration_audit_uses_accepted_employee_ids_for_scope_counts_and_corrections()
	{
		var marker = $"SyntheticIntegration{Guid.NewGuid():N}";
		var visible = await CreateImportEmployeeAsync(marker + "Visible");
		var hidden = await CreateImportEmployeeAsync(marker + "Hidden");
		var actorId = Guid.NewGuid();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var batchId = Guid.NewGuid();
		var visibleRowId = Guid.NewGuid();
		var legacyRowId = Guid.NewGuid();
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			await services.GetRequiredService<IIdentityUserRepository>().InsertAsync(
				new IdentityUser(actorId, marker, $"{marker}@example.test", tenantId));
			var restrictedStage = await services.GetRequiredService<EducationMediumStageManager>()
				.CreateAsync(Factory.SeededMediumId, marker);
			await services.GetRequiredService<IEducationMediumStageRepository>().InsertAsync(restrictedStage);
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
				new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: actorId, educationMediumStageId: restrictedStage.Id));
			await services.GetRequiredService<IRepository<EmployeeOrganizationAssignment, Guid>>().InsertAsync(
				new EmployeeOrganizationAssignment(Guid.NewGuid(), tenantId, visible.Id, restrictedStage.Id));

			var batch = new AttendanceImportBatch(batchId, tenantId, marker, actorId, marker, DateTime.UtcNow,
				null, null, 3, 3, 0, 2, 1, ["Entire batch includes historical rows"], [],
				runSource: AttendanceImportRunSource.Integration);
			batch.MarkConfirmed(3, 2, 1, DateTime.UtcNow);
			await services.GetRequiredService<IRepository<AttendanceImportBatch, Guid>>().InsertAsync(batch);
			var rows = services.GetRequiredService<IRepository<AttendanceImportRow, Guid>>();
			await rows.InsertAsync(NewRow(visibleRowId, 1, "create", hidden.EmployeeCode, visible.Id));
			await rows.InsertAsync(NewRow(Guid.NewGuid(), 2, "replace", visible.EmployeeCode, hidden.Id));
			await rows.InsertAsync(NewRow(legacyRowId, 3, "create", visible.EmployeeCode, null));
			await unit.CompleteAsync();
		}

		using var actor = CreateClientAs(actorId);
		var url = $"{HrAutomatedRunsUrl}/{batchId}";
		var list = (await actor.GetFromJsonAsync<PagedResultDto<AttendanceImportLogListItemDto>>(
			$"{HrAutomatedRunsUrl}?search={marker}", JsonOptions))!;
		list.TotalCount.ShouldBe(1);
		var summary = list.Items.Single();
		summary.TotalRows.ShouldBe(1);
		summary.ValidRows.ShouldBe(1);
		summary.InvalidRows.ShouldBe(0);
		summary.CreateCount.ShouldBe(1);
		summary.ReplaceCount.ShouldBe(0);
		summary.ProcessedRows.ShouldBe(1);
		summary.CreatedCount.ShouldBe(1);
		summary.ReplacedCount.ShouldBe(0);
		summary.HasFullBatchScope.ShouldBeFalse();
		summary.CanOpen.ShouldBeTrue();

		var detail = (await actor.GetFromJsonAsync<AttendanceImportLogDetailDto>(url, JsonOptions))!;
		detail.TotalRows.ShouldBe(summary.TotalRows);
		detail.ErrorsSummary.ShouldBeEmpty();
		var rowsPage = (await actor.GetFromJsonAsync<PagedResultDto<AttendanceImportRowDto>>($"{url}/rows?maxResultCount=1", JsonOptions))!;
		rowsPage.TotalCount.ShouldBe(1);
		rowsPage.Items.Single().EmployeeId.ShouldBe(visible.Id);
		rowsPage.Items.Single().CanEditAttendance.ShouldBeTrue();
		(await actor.GetAsync($"{url}/download-file")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await actor.GetAsync($"{url}/download-error-report")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var wide = await GetAndReadAsync<PagedResultDto<AttendanceImportRowDto>>($"{url}/rows");
		var legacy = wide.Items.Single(row => row.Id == legacyRowId);
		legacy.EmployeeId.ShouldBeNull();
		legacy.CanEditAttendance.ShouldBeFalse();
		legacy.EditUnavailableReason.ShouldBe("employeeIdentityUnavailable");
		var denied = await Client.PostAsJsonAsync($"{url}/rows/save", new AttendanceImportRowsSaveInput
		{
			Entries = [new AttendanceImportRowsSaveEntryDto { RowId = legacyRowId, EmployeeId = visible.Id, AttendanceDate = "11-04-2026", StatusWire = "ABSENT" }]
		}, JsonOptions);
		denied.StatusCode.ShouldBe(HttpStatusCode.Conflict, await denied.Content.ReadAsStringAsync());
		(await denied.Content.ReadAsStringAsync()).ShouldContain("HR:Attendance:ImportEmployeeIdentityUnavailable");

		AttendanceImportRow NewRow(Guid id, int number, string action, string code, Guid? acceptedId) =>
			new(id, tenantId, batchId, number, action, "11-04-2026", code, null, null, null, null,
				"Present", null, [], [], acceptedId);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Hr_Mirror_Automated_Runs_List()
	{
		var (id, fileName) = await CreateConfirmedImportAsync();
		var run = await GetRunAsync(fileName);
		run.Id.ShouldBe(id);
		run.FileName.ShouldBe(fileName);
		run.ProcessedRows.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Lock_And_Unlock_Automated_Run_Idempotently()
	{
		var (id, fileName) = await CreateConfirmedImportAsync();
		var url = $"{HrAutomatedRunsUrl}/{id}/lock";
		(await GetRunAsync(fileName)).IsBatchLocked.ShouldBeFalse();
		foreach (var locked in new[] { true, true, false, false })
		{
			using var response = locked ? await Client.PostAsync(url, null) : await Client.DeleteAsync(url);
			response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
			var run = await GetRunAsync(fileName);
			run.Id.ShouldBe(id);
			run.IsBatchLocked.ShouldBe(locked);
		}
	}

	private async Task<(Guid Id, string FileName)> CreateConfirmedImportAsync()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await CreateImportEmployeeAsync("SyntheticRun");
		var fileName = $"run-{Guid.NewGuid():N}.csv";
		using var upload = BuildCsvUploadWithFileName(fileName,
			$"{ImportDate:dd-MM-yyyy},{employee.EmployeeCode},09:00 AM,05:30 PM,,Regular shift,{employee.FullName},{employee.MobileNo}");
		return (await UploadConfirmAndFindImportAsync(fileName, upload), fileName);
	}

	private async Task<AttendanceImportLogListItemDto> GetRunAsync(string fileName)
	{
		using var response = await Client.GetAsync($"{HrAutomatedRunsUrl}?search={fileName}&skipCount=0&maxResultCount=20");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var page = await response.Content.ReadFromJsonAsync<PagedResultDto<AttendanceImportLogListItemDto>>(JsonOptions);
		return page!.Items.ShouldHaveSingleItem();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Get_Attendance_Import_Logs_List()
	{
		var (id, fileName) = await CreateConfirmedImportAsync();
		using var response = await Client.GetAsync($"{PayrollImportLogsUrl}?search={fileName}&skipCount=0&maxResultCount=20");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<PagedResultDto<AttendanceImportLogListItemDto>>(JsonOptions);
		var item = body!.Items.ShouldHaveSingleItem();
		item.Id.ShouldBe(id);
		Enum.IsDefined(item.Status).ShouldBeTrue();
		item.RunSource.ShouldBe(AttendanceImportRunSource.FileUpload);
		using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
		var row = doc.RootElement.GetProperty("items")[0];
		row.GetProperty("status").ValueKind.ShouldBe(JsonValueKind.Number);
		row.GetProperty("runSource").ValueKind.ShouldBe(JsonValueKind.Number);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Filter_By_Normalized_Payroll_Month_Formats()
	{
		var (id, fileName) = await CreateConfirmedImportAsync();
		foreach (var month in new[] { "2026-04", "APRIL-2026" })
		{
			using var response = await Client.GetAsync(
				$"{PayrollImportLogsUrl}?search={fileName}&payrollMonth={month}&skipCount=0&maxResultCount=20");
			response.StatusCode.ShouldBe(HttpStatusCode.OK);
			var page = await response.Content.ReadFromJsonAsync<PagedResultDto<AttendanceImportLogListItemDto>>(JsonOptions);
			page!.TotalCount.ShouldBe(1);
			page.Items.ShouldHaveSingleItem().Id.ShouldBe(id);
		}
		var excluded = await Client.GetFromJsonAsync<PagedResultDto<AttendanceImportLogListItemDto>>(
			$"{PayrollImportLogsUrl}?search={fileName}&payrollMonth=2026-05", JsonOptions);
		excluded!.TotalCount.ShouldBe(0);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Invalid_Payroll_Month_Filter()
	{
		var response = await Client.GetAsync($"{PayrollImportLogsUrl}?payrollMonth=NOT-A-MONTH");
		await response.ShouldRejectAsync("HR:Payroll:030005");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Import_save_without_status_or_punch_edits_must_not_mark_present()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await CreateImportEmployeeAsync("ImportNoStatus");
		var fileName = $"import-no-status-{Guid.NewGuid():N}.csv";
		using var upload = BuildCsvUploadWithFileName(fileName,
			$"{ImportDate:dd-MM-yyyy},{employee.EmployeeCode},,,FullDayLeave,Absent,{employee.FullName},{employee.MobileNo}");
		var importId = await UploadConfirmAndFindImportAsync(fileName, upload);
		var row = (await GetRowsAsync(importId)).Items.Single();
		row.StatusCode.ShouldBe(AttendanceImportRowStatusCode.Absent);
		var response = await Client.PostAsJsonAsync($"{HrAutomatedRunsUrl}/{importId}/rows/save", new
		{
			entries = new[] { new { rowId = row.Id, employeeId = employee.Id, row.AttendanceDate, remarks = "Note only" } }
		});
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await GetRowsAsync(importId)).Items.Single().StatusCode.ShouldBe(AttendanceImportRowStatusCode.Absent);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Attendance_Import_Log_Detail_And_Rows()
	{
		var employee = await CreateImportEmployeeAsync("ImportLogDetail");
		var fileName = $"import-detail-{Guid.NewGuid():N}.csv";
		using var upload = BuildCsvUploadWithFileName(
			fileName,
			$"{ImportDate:dd-MM-yyyy},{employee.EmployeeCode},,,FullDayLeave,Approved leave,{employee.FullName},{employee.MobileNo}");
		var importId = await UploadConfirmAndFindImportAsync(fileName, upload);
		var detailResponse = await Client.GetAsync($"{PayrollImportLogsUrl}/{importId}");
		detailResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var detailJson = await detailResponse.Content.ReadAsStringAsync();
		using (var detailDoc = JsonDocument.Parse(detailJson))
		{
			var root = detailDoc.RootElement;
			root.GetProperty("id").GetString().ShouldNotBeNullOrWhiteSpace();
			root.GetProperty("runSource").ValueKind.ShouldBe(JsonValueKind.Number);
			root.GetProperty("externalCorrelationId").ValueKind.ShouldBeOneOf(JsonValueKind.String, JsonValueKind.Null);
			root.GetProperty("integrationProvider").ValueKind.ShouldBeOneOf(JsonValueKind.String, JsonValueKind.Null);
			root.GetProperty("isBatchLocked").ValueKind.ShouldBeOneOf(JsonValueKind.True, JsonValueKind.False);
		}

		var rowsResponse = await Client.GetAsync($"{PayrollImportLogsUrl}/{importId}/rows?skipCount=0&maxResultCount=50");
		rowsResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var rowsJson = await rowsResponse.Content.ReadAsStringAsync();
		using (var rowsDoc = JsonDocument.Parse(rowsJson))
		{
			var rowsRoot = rowsDoc.RootElement;
			rowsRoot.GetProperty("totalCount").GetInt32().ShouldBeGreaterThan(0);
			var items = rowsRoot.GetProperty("items");
			items.ValueKind.ShouldBe(JsonValueKind.Array);
			items.GetArrayLength().ShouldBeGreaterThan(0);
			var first = items[0];
			first.GetProperty("id").GetString().ShouldNotBeNullOrWhiteSpace();
			first.GetProperty("employeeId").GetString().ShouldNotBeNullOrWhiteSpace();
			first.GetProperty("statusCode").ValueKind.ShouldBe(JsonValueKind.Number);
			first.GetProperty("status").ValueKind.ShouldBe(JsonValueKind.String);
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Download_Original_Attendance_Import_File()
	{
		var employee = await CreateImportEmployeeAsync("ImportDownload");
		var fileName = $"download-original-{Guid.NewGuid():N}.csv";
		using var upload = BuildCsvUploadWithFileName(
			fileName,
			$"{ImportDate:dd-MM-yyyy},{employee.EmployeeCode},09:00 AM,05:30 PM,,Regular shift,{employee.FullName},{employee.MobileNo}");

		var importId = await UploadConfirmAndFindImportAsync(fileName, upload);

		var response = await Client.GetAsync($"{HrAutomatedRunsUrl}/{importId}/download-file");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		response.Content.Headers.ContentType?.MediaType.ShouldBe("text/csv");
		GetDownloadFileName(response).ShouldBe(fileName);
		var bytes = await response.Content.ReadAsByteArrayAsync();
		bytes.Length.ShouldBeGreaterThan(0);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Download_Attendance_Import_Error_Report()
	{
		var fileName = $"download-errors-{Guid.NewGuid():N}.csv";
		using var upload = BuildCsvUploadWithFileName(
			fileName,
			"11-04-2026,UNKNOWN-EMP,09:00 AM,05:30 PM,,Unknown employee,Missing Person,9876543210");

		var importId = await UploadPreviewAndFindImportAsync(fileName, upload);

		var response = await Client.GetAsync($"{HrAutomatedRunsUrl}/{importId}/download-error-report");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		response.Content.Headers.ContentType?.MediaType.ShouldBe("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
		GetDownloadFileName(response).ShouldBe($"{Path.GetFileNameWithoutExtension(fileName)}-error-report.xlsx");
		var bytes = await response.Content.ReadAsByteArrayAsync();
		bytes.Length.ShouldBeGreaterThan(0);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_Clear_Response_When_Error_Report_Has_No_Error_Rows()
	{
		var employee = await CreateImportEmployeeAsync("ImportNoErrors");
		var fileName = $"download-no-errors-{Guid.NewGuid():N}.csv";
		using var upload = BuildCsvUploadWithFileName(
			fileName,
			$"{ImportDate:dd-MM-yyyy},{employee.EmployeeCode},09:00 AM,05:30 PM,,Regular shift,{employee.FullName},{employee.MobileNo}");

		var importId = await UploadConfirmAndFindImportAsync(fileName, upload);

		var response = await Client.GetAsync($"{HrAutomatedRunsUrl}/{importId}/download-error-report");
		await response.ShouldRejectAsync("HR:Leave:020207");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Save_Import_Row_Status_Edit_And_Reflect_On_Refetch()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await CreateImportEmployeeAsync("ImportRowEdit");
		var fileName = $"row-edit-{Guid.NewGuid():N}.csv";
		var attendanceDate = ImportDate.ToString("dd-MM-yyyy");
		using var upload = BuildCsvUploadWithFileName(
			fileName,
			$"{attendanceDate},{employee.EmployeeCode},09:00 AM,05:30 PM,,Regular shift,{employee.FullName},{employee.MobileNo}");

		var importId = await UploadConfirmAndFindImportAsync(fileName, upload);
		var rows = await GetRowsAsync(importId);
		var row = rows.Items[0];
		row.StatusCode.ShouldBe(AttendanceImportRowStatusCode.Present);

		var saveResponse = await Client.PostAsJsonAsync($"{HrAutomatedRunsUrl}/{importId}/rows/save", new AttendanceImportRowsSaveInput
		{
			Entries =
			[
				new AttendanceImportRowsSaveEntryDto
				{
					RowId = row.Id,
					EmployeeId = row.EmployeeId!.Value,
					AttendanceDate = row.AttendanceDate,
					StatusWire = "Absent",
					InPunchEdit = new() { Operation = "clear" },
					OutPunchEdit = new() { Operation = "clear" },
					Remarks = "Corrected from import summary"
				}
			]
		}, JsonOptions);

		saveResponse.StatusCode.ShouldBe(
			HttpStatusCode.OK,
			await saveResponse.Content.ReadAsStringAsync());
		var saved = await saveResponse.Content.ReadFromJsonAsync<AttendanceImportRowsSaveOutput>(JsonOptions);
		saved.ShouldNotBeNull();
		saved.UpsertedCount.ShouldBe(1);

		var refreshedRows = await GetRowsAsync(importId);
		refreshedRows.Items[0].StatusCode.ShouldBe(AttendanceImportRowStatusCode.Absent);
		refreshedRows.Items[0].Status.ShouldBe("FullDayLeave");

		var dayResponse = await Client.GetAsync(
			$"/api/hr/attendance/take-attendance/day?attendanceDate={attendanceDate}&skipCount=0&maxResultCount=20&search={Uri.EscapeDataString(employee.FirstName)}");
		dayResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var day = await dayResponse.Content.ReadFromJsonAsync<TakeAttendanceDayResponse>(JsonOptions);
		day.ShouldNotBeNull();
		day.Items.ShouldContain(x => x.EmployeeId == employee.Id && x.Status == TakeAttendanceStatus.Absent);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Import_Row_Save_When_Batch_Is_Locked()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await CreateImportEmployeeAsync("ImportRowLock");
		var fileName = $"row-lock-{Guid.NewGuid():N}.csv";
		var attendanceDate = ImportDate.ToString("dd-MM-yyyy");
		using var upload = BuildCsvUploadWithFileName(
			fileName,
			$"{attendanceDate},{employee.EmployeeCode},09:00 AM,05:30 PM,,Regular shift,{employee.FullName},{employee.MobileNo}");

		var importId = await UploadConfirmAndFindImportAsync(fileName, upload);
		var rows = await GetRowsAsync(importId);
		var row = rows.Items[0];

		var lockResponse = await Client.PostAsync($"{HrAutomatedRunsUrl}/{importId}/lock", null);
		lockResponse.StatusCode.ShouldBe(HttpStatusCode.NoContent);

		var saveResponse = await Client.PostAsJsonAsync($"{HrAutomatedRunsUrl}/{importId}/rows/save", new AttendanceImportRowsSaveInput
		{
			Entries =
			[
				new AttendanceImportRowsSaveEntryDto
				{
					RowId = row.Id,
					EmployeeId = row.EmployeeId!.Value,
					AttendanceDate = row.AttendanceDate,
					StatusWire = "Absent"
				}
			]
		}, JsonOptions);

		saveResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Theory]
	[InlineData("-01:00")]
	[InlineData("1.01:00:00")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Import_log_rejects_durations_without_changing_the_row(string duration)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await CreateImportEmployeeAsync("InvalidDuration");
		var fileName = $"bad-time-{Guid.NewGuid():N}.csv";
		using var upload = BuildCsvUploadWithFileName(fileName,
			$"{ImportDate:dd-MM-yyyy},{employee.EmployeeCode},09:00 AM,05:30 PM,,Regular shift,{employee.FullName},{employee.MobileNo}");
		var importId = await UploadConfirmAndFindImportAsync(fileName, upload);
		var row = (await GetRowsAsync(importId)).Items.Single();

		using var response = await Client.PostAsJsonAsync($"{HrAutomatedRunsUrl}/{importId}/rows/save", new AttendanceImportRowsSaveInput
		{
			Entries =
			[
				new AttendanceImportRowsSaveEntryDto
				{
					RowId = row.Id, EmployeeId = row.EmployeeId, AttendanceDate = row.AttendanceDate,
					StatusWire = "Present", InTime = duration, OutTime = "17:30"
				}
			]
		}, JsonOptions);
		await response.ShouldRejectAsync("HR:Leave:020216");
		var unchanged = (await GetRowsAsync(importId)).Items.Single();
		unchanged.TimeIn.ShouldBe(row.TimeIn);
		unchanged.TimeOut.ShouldBe(row.TimeOut);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Preserve_Import_Row_Time_Values_When_Saving_Unchanged_Present_Row()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await CreateImportEmployeeAsync("ImportRowTime");
		var fileName = $"row-time-{Guid.NewGuid():N}.csv";
		var attendanceDate = ImportDate.ToString("dd-MM-yyyy");
		using var upload = BuildCsvUploadWithFileName(
			fileName,
			$"{attendanceDate},{employee.EmployeeCode},09:00 AM,05:30 PM,,Regular shift,{employee.FullName},{employee.MobileNo}");

		var importId = await UploadConfirmAndFindImportAsync(fileName, upload);
		var row = (await GetRowsAsync(importId)).Items[0];

		var saveResponse = await Client.PostAsJsonAsync($"{HrAutomatedRunsUrl}/{importId}/rows/save", new AttendanceImportRowsSaveInput
		{
			Entries =
			[
				new AttendanceImportRowsSaveEntryDto
				{
					RowId = row.Id,
					EmployeeId = row.EmployeeId!.Value,
					AttendanceDate = row.AttendanceDate,
					StatusWire = "Present",
					InPunchEdit = new() { Operation = "keep" },
					OutPunchEdit = new() { Operation = "keep" },
					Remarks = row.Remarks
				}
			]
		}, JsonOptions);

		saveResponse.StatusCode.ShouldBe(
			HttpStatusCode.OK,
			await saveResponse.Content.ReadAsStringAsync());
		var refreshedRow = (await GetRowsAsync(importId)).Items[0];
		refreshedRow.StatusCode.ShouldBe(AttendanceImportRowStatusCode.Present);
		refreshedRow.TimeIn.ShouldBe("09:00");
		refreshedRow.TimeOut.ShouldBe("17:30");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Return_Current_Saved_Punches_Separately_From_Confirmed_Import_Values()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await CreateImportEmployeeAsync("ImportCurrentPunches");
		var fileName = $"row-current-punches-{Guid.NewGuid():N}.csv";
		using var upload = BuildCsvUploadWithFileName(
			fileName,
			$"{ImportDate:dd-MM-yyyy},{employee.EmployeeCode},09:00 AM,05:30 PM,,Regular shift,{employee.FullName},{employee.MobileNo}");
		var importId = await UploadConfirmAndFindImportAsync(fileName, upload);
		var auditRow = (await GetRowsAsync(importId)).Items.Single();
		var currentIn = new DateTimeOffset(ImportDate.ToDateTime(new TimeOnly(8, 22, 43)), TimeSpan.FromHours(5.5))
			.AddTicks(1_234_560);

		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>()
			.Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>()
			.Begin(new AbpUnitOfWorkOptions(), requiresNew: true);
		var repository = scope.ServiceProvider.GetRequiredService<IRepository<EmployeeAttendance, Guid>>();
		var query = await repository.GetQueryableAsync();
		var attendance = query.Single(row => row.EmployeeId == employee.Id && row.AttendanceDate == ImportDate);
		attendance.TimeIn = currentIn;
		attendance.TimeOut = null;
		await repository.UpdateAsync(attendance);
		await uow.CompleteAsync();

		var row = (await GetRowsAsync(importId)).Items.Single();
		row.HasSavedAttendance.ShouldBeTrue();
		row.SavedAttendanceTimeIn.ShouldBe(currentIn);
		row.SavedAttendanceTimeOut.ShouldBeNull();
		row.TimeIn.ShouldBe(auditRow.TimeIn);
		row.TimeOut.ShouldBe(auditRow.TimeOut);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Import_row_rejects_other_school_dates_and_accepts_same_day_corrections()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await CreateImportEmployeeAsync("ImportRowNormalize");
		var fileName = $"row-normalize-{Guid.NewGuid():N}.csv";
		using var upload = BuildCsvUploadWithFileName(
			fileName,
			$"{ImportDate:dd-MM-yyyy},{employee.EmployeeCode},09:00 AM,05:30 PM,,Regular shift,{employee.FullName},{employee.MobileNo}");

		var importId = await UploadConfirmAndFindImportAsync(fileName, upload);
		var row = (await GetRowsAsync(importId)).Items[0];

		Task<HttpResponseMessage> ReplaceAsync(string arrival, string departure) =>
			Client.PostAsJsonAsync($"{HrAutomatedRunsUrl}/{importId}/rows/save", new AttendanceImportRowsSaveInput
		{
			Entries =
			[
				new AttendanceImportRowsSaveEntryDto
				{
					RowId = row.Id,
					EmployeeId = row.EmployeeId!.Value,
					AttendanceDate = row.AttendanceDate,
					StatusWire = "Present",
					InPunchEdit = new() { Operation = "replace", Value = arrival },
					OutPunchEdit = new() { Operation = "replace", Value = departure },
					Remarks = "Correct shift punches"
				}
			]
		}, JsonOptions);

		var invalid = await ReplaceAsync("2026-05-20T09:15:00-07:00", "2026-05-20T17:45:00-07:00");
		invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await invalid.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.AttendancePunchEditInvalid);
		var unchanged = await GetAttendanceAsync(employee.Id, ImportDate);
		unchanged.TimeIn!.Value.TimeOfDay.ShouldBe(new TimeSpan(9, 0, 0));
		unchanged.TimeOut!.Value.TimeOfDay.ShouldBe(new TimeSpan(17, 30, 0));

		var saveResponse = await ReplaceAsync($"{ImportDate:yyyy-MM-dd}T09:15:00", $"{ImportDate:yyyy-MM-dd}T17:45:00");
		saveResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await saveResponse.Content.ReadAsStringAsync());
		var attendance = await GetAttendanceAsync(employee.Id, ImportDate);
		DateOnly.FromDateTime(attendance.TimeIn!.Value.DateTime).ShouldBe(ImportDate);
		DateOnly.FromDateTime(attendance.TimeOut!.Value.DateTime).ShouldBe(ImportDate);
		attendance.TimeIn.Value.TimeOfDay.ShouldBe(new TimeSpan(9, 15, 0));
		attendance.TimeOut.Value.TimeOfDay.ShouldBe(new TimeSpan(17, 45, 0));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Import_Row_Save_When_Request_Does_Not_Match_Row()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await CreateImportEmployeeAsync("ImportRowMismatch");
		var otherEmployee = await CreateImportEmployeeAsync("ImportRowMismatchOther");
		var fileName = $"row-mismatch-{Guid.NewGuid():N}.csv";
		var attendanceDate = ImportDate.ToString("dd-MM-yyyy");
		using var upload = BuildCsvUploadWithFileName(
			fileName,
			$"{attendanceDate},{employee.EmployeeCode},09:00 AM,05:30 PM,,Regular shift,{employee.FullName},{employee.MobileNo}");

		var importId = await UploadConfirmAndFindImportAsync(fileName, upload);
		var row = (await GetRowsAsync(importId)).Items[0];

		var wrongEmployeeResponse = await Client.PostAsJsonAsync($"{HrAutomatedRunsUrl}/{importId}/rows/save", new AttendanceImportRowsSaveInput
		{
			Entries =
			[
				new AttendanceImportRowsSaveEntryDto
				{
					RowId = row.Id,
					EmployeeId = otherEmployee.Id,
					AttendanceDate = row.AttendanceDate,
					StatusWire = "Absent"
				}
			]
		}, JsonOptions);
		wrongEmployeeResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		var wrongDateResponse = await Client.PostAsJsonAsync($"{HrAutomatedRunsUrl}/{importId}/rows/save", new AttendanceImportRowsSaveInput
		{
			Entries =
			[
				new AttendanceImportRowsSaveEntryDto
				{
					RowId = row.Id,
					EmployeeId = row.EmployeeId!.Value,
					AttendanceDate = ImportDate.AddDays(-1).ToString("dd-MM-yyyy"),
					StatusWire = "Absent"
				}
			]
		}, JsonOptions);
		wrongDateResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		var duplicateRowResponse = await Client.PostAsJsonAsync($"{HrAutomatedRunsUrl}/{importId}/rows/save", new AttendanceImportRowsSaveInput
		{
			Entries =
			[
				new AttendanceImportRowsSaveEntryDto
				{
					RowId = row.Id,
					EmployeeId = row.EmployeeId!.Value,
					AttendanceDate = row.AttendanceDate,
					StatusWire = "Absent"
				},
				new AttendanceImportRowsSaveEntryDto
				{
					RowId = row.Id,
					EmployeeId = row.EmployeeId!.Value,
					AttendanceDate = row.AttendanceDate,
					StatusWire = "Present"
				}
			]
		}, JsonOptions);
		duplicateRowResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		var invalidStatusResponse = await Client.PostAsJsonAsync($"{HrAutomatedRunsUrl}/{importId}/rows/save", new AttendanceImportRowsSaveInput
		{
			Entries =
			[
				new AttendanceImportRowsSaveEntryDto
				{
					RowId = row.Id,
					EmployeeId = row.EmployeeId!.Value,
					AttendanceDate = row.AttendanceDate,
					StatusWire = "Pending"
				}
			]
		}, JsonOptions);
		invalidStatusResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Theory]
	[InlineData(SalarySlipStatus.Finalized)]
	[InlineData(SalarySlipStatus.Paid)]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Import_Row_Save_When_Payroll_Month_Is_Immutable(
		SalarySlipStatus status)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await CreateImportEmployeeAsync("ImportRowPayrollLocked");
		var fileName = $"row-payroll-locked-{Guid.NewGuid():N}.csv";
		var attendanceDate = ImportDate.ToString("dd-MM-yyyy");
		using var upload = BuildCsvUploadWithFileName(
			fileName,
			$"{attendanceDate},{employee.EmployeeCode},09:00 AM,05:30 PM,,Regular shift,{employee.FullName},{employee.MobileNo}");

		var importId = await UploadConfirmAndFindImportAsync(fileName, upload);
		var row = (await GetRowsAsync(importId)).Items[0];
		var salarySlipId = await SeedImmutableSalarySlipAsync(
			employee.Id,
			ImportDate.ToString("yyyy-MM"),
			status);

		try
		{
			var saveResponse = await Client.PostAsJsonAsync($"{HrAutomatedRunsUrl}/{importId}/rows/save", new AttendanceImportRowsSaveInput
			{
				Entries =
				[
					new AttendanceImportRowsSaveEntryDto
					{
						RowId = row.Id,
						EmployeeId = row.EmployeeId!.Value,
						AttendanceDate = row.AttendanceDate,
						StatusWire = "Absent"
					}
				]
			}, JsonOptions);

			saveResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		}
		finally
		{
			await DeleteSalarySlipAsync(salarySlipId);
		}
	}

	private async Task DeleteSalarySlipAsync(Guid salarySlipId)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var salarySlipRepository = scope.ServiceProvider.GetRequiredService<IRepository<SalarySlip, Guid>>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			await salarySlipRepository.DeleteAsync(salarySlipId, autoSave: false);
			await uow.CompleteAsync();
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Multi_Month_Import_File()
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "ImportLogMultiMonth", factory: Factory);
		var fileName = $"mixed-{Guid.NewGuid():N}.csv";
		using var upload = BuildCsvUploadWithFileName(fileName,
			$"11-04-2026,{employee.EmployeeCode},09:00 AM,05:30 PM,,Regular shift,{employee.FullName},{employee.MobileNo}",
			$"12-05-2026,{employee.EmployeeCode},09:00 AM,05:30 PM,,Regular shift,{employee.FullName},{employee.MobileNo}");

		var response = await Client.PostAsync($"{AttendanceImportUrl}/preview", upload);
		await response.ShouldRejectAsync("HR:Leave:020210");
		var page = await Client.GetFromJsonAsync<PagedResultDto<AttendanceImportLogListItemDto>>(
			$"{PayrollImportLogsUrl}?search={fileName}", JsonOptions);
		page!.TotalCount.ShouldBe(0);
	}

	private async Task<PersonalInfoResponse> CreateImportEmployeeAsync(string name)
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(
			Client, name, dateOfJoining: ImportDate.ToDateTime(TimeOnly.MinValue), factory: Factory);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		await EmployeeTestHelper.SetWorkShiftForTestAsync(Factory, employee.Id, Factory.SeededShiftId, ImportDate);
		return employee;
	}

	private async Task<Guid> UploadConfirmAndFindImportAsync(string fileName, MultipartFormDataContent upload)
	{
		var previewResponse = await Client.PostAsync($"{AttendanceImportUrl}/preview", upload);
		previewResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var preview = await previewResponse.Content.ReadFromJsonAsync<AttendanceImportPreviewResponseDto>(JsonOptions);
		preview.ShouldNotBeNull();
		preview.CanConfirm.ShouldBeTrue(string.Join(", ", preview.Rows.SelectMany(row => row.Errors)));
		preview.PreviewToken.ShouldNotBeNullOrWhiteSpace();

		var confirmResponse = await Client.PostAsJsonAsync($"{AttendanceImportUrl}/confirm", new AttendanceImportConfirmRequestDto
		{
			PreviewToken = preview.PreviewToken!
		}, JsonOptions);
		confirmResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var listResponse = await Client.GetAsync(
			$"{HrAutomatedRunsUrl}?search={Uri.EscapeDataString(fileName)}&skipCount=0&maxResultCount=5");
		listResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var listBody = await listResponse.Content.ReadFromJsonAsync<PagedResultDto<AttendanceImportLogListItemDto>>(JsonOptions);
		listBody.ShouldNotBeNull();
		listBody.Items.Count.ShouldBe(1);
		return listBody.Items[0].Id;
	}

	private async Task<Guid> UploadPreviewAndFindImportAsync(string fileName, MultipartFormDataContent upload)
	{
		var previewResponse = await Client.PostAsync($"{AttendanceImportUrl}/preview", upload);
		previewResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var listResponse = await Client.GetAsync(
			$"{HrAutomatedRunsUrl}?search={Uri.EscapeDataString(fileName)}&skipCount=0&maxResultCount=5");
		listResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var listBody = await listResponse.Content.ReadFromJsonAsync<PagedResultDto<AttendanceImportLogListItemDto>>(JsonOptions);
		listBody.ShouldNotBeNull();
		listBody.Items.Count.ShouldBe(1);
		return listBody.Items[0].Id;
	}

	private async Task<PagedResultDto<AttendanceImportRowDto>> GetRowsAsync(Guid importId)
	{
		var rowsResponse = await Client.GetAsync($"{HrAutomatedRunsUrl}/{importId}/rows?skipCount=0&maxResultCount=50");
		rowsResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var rows = await rowsResponse.Content.ReadFromJsonAsync<PagedResultDto<AttendanceImportRowDto>>(JsonOptions);
		rows.ShouldNotBeNull();
		rows.Items.Count.ShouldBeGreaterThan(0);
		return rows;
	}

	private async Task<Guid> SeedImmutableSalarySlipAsync(
		Guid employeeId,
		string monthYear,
		SalarySlipStatus status)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var salarySlipRepository = scope.ServiceProvider.GetRequiredService<IRepository<SalarySlip, Guid>>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		var salarySlip = CreateSalarySlip(tenantId, employeeId, monthYear);
		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			if (status == SalarySlipStatus.Finalized)
			{
				salarySlip.FinalizeSlip();
			}
			else
			{
				typeof(SalarySlip)
					.GetProperty(nameof(SalarySlip.Status))!
					.SetValue(salarySlip, status);
			}
			await salarySlipRepository.InsertAsync(salarySlip, autoSave: false);
			await uow.CompleteAsync();
		}
		return salarySlip.Id;
	}

	private async Task<EmployeeAttendance> GetAttendanceAsync(Guid employeeId, DateOnly attendanceDate)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var attendanceRepository = scope.ServiceProvider.GetRequiredService<IRepository<EmployeeAttendance, Guid>>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var query = await attendanceRepository.GetQueryableAsync();
			var attendance = query.Single(x => x.EmployeeId == employeeId && x.AttendanceDate == attendanceDate);
			await uow.CompleteAsync();
			return attendance;
		}
	}

	private static SalarySlip CreateSalarySlip(Guid tenantId, Guid employeeId, string monthYear)
	{
		var constructor = typeof(SalarySlip).GetConstructor(
			BindingFlags.Instance | BindingFlags.NonPublic,
			binder: null,
			[
				typeof(Guid),
				typeof(Guid?),
				typeof(Guid),
				typeof(string),
				typeof(List<SalarySlipLineItem>),
				typeof(List<SalarySlipLineItem>),
				typeof(DateTime),
				typeof(string)
			],
			modifiers: null);

		constructor.ShouldNotBeNull();
		return (SalarySlip)constructor.Invoke(
		[
			Guid.NewGuid(),
			tenantId,
			employeeId,
			monthYear,
			new List<SalarySlipLineItem>
			{
				new()
				{
					Name = "Basic",
					Amount = 1000m,
					IsFixed = true,
					ComponentType = SalaryComponentType.Fixed,
					DependOn = SalaryComponentDependency.None
				}
			},
			new List<SalarySlipLineItem>(),
			DateTime.UtcNow,
			"Finalized payroll lock test"
		]);
	}

	private static MultipartFormDataContent BuildCsvUpload(params string[] rows)
	{
		return BuildCsvUploadWithFileName($"attendance-{Guid.NewGuid():N}.csv", rows);
	}

	private static MultipartFormDataContent BuildCsvUploadWithFileName(string fileName, params string[] rows)
	{
		var content = new MultipartFormDataContent();
		var csv = string.Join(Environment.NewLine,
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			string.Join(Environment.NewLine, rows));

		var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
		file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
		content.Add(file, "File", fileName);
		return content;
	}

	private static string? GetDownloadFileName(HttpResponseMessage response) =>
		response.Content.Headers.ContentDisposition?.FileNameStar ??
		response.Content.Headers.ContentDisposition?.FileName?.Trim('"');
}
