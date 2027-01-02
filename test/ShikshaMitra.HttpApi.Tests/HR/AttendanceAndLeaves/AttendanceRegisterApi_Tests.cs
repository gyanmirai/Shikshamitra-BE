using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationMediums;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class AttendanceRegisterApi_Tests(ShikshaMitraApiTestFactory factory) : AttendanceApiTestBase(factory)
{
	private const string RegisterUrl = "/api/hr/attendance/register";

	private sealed class SharedCalendar(AttendanceCaptureMode? mode, DateOnly? holiday = null) : IAttendanceSummaryCalendarReader
	{
		public Task<AttendanceSummaryCalendar?> TryReadSharedAsync(DateOnly start, DateOnly end) =>
			Task.FromResult<AttendanceSummaryCalendar?>(new(mode, holiday is { } date
				? new Dictionary<DateOnly, string> { [date] = "Closed" }
				: new Dictionary<DateOnly, string>()));
	}

	[Fact]
	public async Task Shared_holidays_cover_partial_service_without_resolving_capture_for_complete_punches()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var day = SeededAttendanceCalendar.WorkingDay;
		var employee = await CreateActiveRegisterEmployeeAsync($"Partial{Guid.NewGuid():N}", day.ToDateTime(TimeOnly.MinValue));
		await SeedAttendanceAsync(employee.Id, day, null, timeIn: new TimeOnly(9, 0), timeOut: new TimeOnly(17, 0));

		using var scope = Factory.Services.CreateScope();
		using var school = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var capture = new Lazy<AttendanceCaptureModeReadLookupReader>(
			() => scope.ServiceProvider.GetRequiredService<AttendanceCaptureModeReadLookupReader>());
		var reader = ActivatorUtilities.CreateInstance<AttendanceRegisterRowReader>(scope.ServiceProvider, new SharedCalendar(null, day), capture);
		var input = new GetGroupedAttendanceRegisterInput { IncludeDays = false, EmployeeId = employee.Id };
		var batches = await reader.LoadBatchesAsync(input, day.AddDays(-1), day,
			new UserScopeContext { HasWildcardAcademicYear = true }, aggregate: true);

		var row = batches.Rows.Single().Single();
		row.AttendanceDate.ShouldBe(day);
		row.IsHoliday.ShouldBeTrue();
		row.IsMarked.ShouldBeTrue();
		capture.IsValueCreated.ShouldBeFalse();
	}

	[Fact]
	public async Task Expansion_on_an_ordinary_day_skips_unrelated_assignments_and_uses_current_capture_rules()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		// Keep the entire payroll month before the dashboard group's September assignment and October holiday.
		var day = SeededAttendanceCalendar.WorkingDay.AddDays(-56);
		var employee = await CreateActiveRegisterEmployeeAsync($"Detail{Guid.NewGuid():N}", day.AddDays(-1).ToDateTime(TimeOnly.MinValue));
		await AssignBrokenEmployeePolicyAsync(Guid.NewGuid(), day);

		async Task<AttendanceCaptureMode> ReadAsync(bool expectUniform)
		{
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			using var school = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			Assert.Null(await services.GetRequiredService<IAttendanceSummaryCalendarReader>().TryReadSharedAsync(day, day));
			var capture = new Lazy<AttendanceCaptureModeReadLookupReader>(services.GetRequiredService<AttendanceCaptureModeReadLookupReader>);
			var reader = ActivatorUtilities.CreateInstance<AttendanceRegisterRowReader>(services, capture);
			var input = new GetGroupedAttendanceRegisterInput { IncludeDays = true, EmployeeId = employee.Id };
			var batches = await reader.LoadBatchesAsync(input, day, day, new UserScopeContext { HasWildcardAcademicYear = true });
			var row = Assert.Single(Assert.Single(batches.Rows));
			Assert.NotNull(row.Calendar.Policy);
			Assert.Equal(row.Calendar.Policy.CaptureMode, row.CaptureMode);
			if (expectUniform) Assert.False(capture.IsValueCreated);
			return row.CaptureMode;
		}

		var original = await ReadAsync(expectUniform: true);
		var mode = original == AttendanceCaptureMode.ManualStatus
			? AttendanceCaptureMode.ManualWithTime : AttendanceCaptureMode.ManualStatus;
		await AssignCapturePolicyAsync(employee.Id, day, mode);
		Assert.Equal(mode, await ReadAsync(expectUniform: false));
	}

	[Fact]
	public async Task Shared_capture_counts_only_incomplete_present_marks_without_returning_one_row_per_missing_date()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var day = SeededAttendanceCalendar.WorkingDay;
		var employee = await CreateActiveRegisterEmployeeAsync($"Shared{Guid.NewGuid():N}", day.AddDays(-1).ToDateTime(TimeOnly.MinValue));
		await SeedAttendanceAsync(employee.Id, day, null);
		await SeedAttendanceAsync(employee.Id, day.AddDays(1), null, timeIn: new TimeOnly(9, 0));
		await SeedAttendanceAsync(employee.Id, day.AddDays(2), null, timeIn: new TimeOnly(9, 0), timeOut: new TimeOnly(17, 0));
		await SeedAttendanceAsync(employee.Id, day.AddDays(3), null, status: EmployeeAttendanceStatusType.HalfDayLeave);
		await SeedAttendanceAsync(employee.Id, day.AddDays(4), null, status: EmployeeAttendanceStatusType.FullDayLeave);

		using var scope = Factory.Services.CreateScope();
		using var school = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var input = new GetGroupedAttendanceRegisterInput { IncludeDays = false, EmployeeId = employee.Id };
		foreach (var mode in Enum.GetValues<AttendanceCaptureMode>())
		{
			var capture = new Lazy<AttendanceCaptureModeReadLookupReader>(
				() => scope.ServiceProvider.GetRequiredService<AttendanceCaptureModeReadLookupReader>());
			var reader = ActivatorUtilities.CreateInstance<AttendanceRegisterRowReader>(scope.ServiceProvider, new SharedCalendar(mode), capture);
			var batches = await reader.LoadBatchesAsync(input, day, day.AddDays(4),
				new UserScopeContext { HasWildcardAcademicYear = true }, aggregate: true);
			var summaries = Assert.IsType<RegisterSummaries>(batches.Summaries);
			summaries.IncompletePunches.ShouldBeEmpty();
			capture.IsValueCreated.ShouldBeFalse();
			var totals = summaries.ByEmployee[employee.Id];
			totals.Present.ShouldBe(3);
			totals.MissingPunch.ShouldBe(mode == AttendanceCaptureMode.ManualStatus ? 0 : 2);
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Compact_register_matches_detail_for_mixed_employment_periods_policies_and_filters()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var marker = $"Rollup{Guid.NewGuid():N}";
		var day = SeededAttendanceCalendar.WorkingDay;
		var start = day.ToDateTime(TimeOnly.MinValue);
		var whole = await CreateActiveRegisterEmployeeAsync(marker + "A", start.AddDays(-15));
		var joining = await CreateActiveRegisterEmployeeAsync(marker + "B", start.AddDays(2));
		var manual = await CreateActiveRegisterEmployeeAsync(marker + "C", start.AddDays(-15));
		await AssignCapturePolicyAsync(manual.Id, day, AttendanceCaptureMode.ManualStatus);
		await SeedAttendanceAsync(manual.Id, day, null);
		await SeedAttendanceAsync(whole.Id, day, EmployeeTestHelper.DefaultMediumStageId, timeIn: new TimeOnly(9, 0));
		await SeedAttendanceAsync(whole.Id, day.AddDays(1), null, status: EmployeeAttendanceStatusType.HalfDayLeave);
		await SeedAttendanceAsync(whole.Id, day.AddDays(2), null, status: EmployeeAttendanceStatusType.FullDayLeave);
		await SeedAttendanceAsync(joining.Id, day.AddDays(2), null, timeIn: new TimeOnly(9, 0), timeOut: new TimeOnly(17, 0));
		await SeedAttendanceAsync(joining.Id, day.AddDays(3), null, timeIn: new TimeOnly(9, 0));
		await AssignCapturePolicyAsync(joining.Id, day.AddDays(4), AttendanceCaptureMode.ManualStatus);
		await SeedAttendanceAsync(joining.Id, day.AddDays(4), null);

		var query = $"{RegisterUrl}/grouped?search={marker}&startDate={day:yyyy-MM-dd}&endDate={day.AddDays(32):yyyy-MM-dd}";
		foreach (var filter in new[]
		{
			"", "&exceptionFilter=Absent", "&exceptionFilter=MissingPunch", "&status=HalfDayLeave",
			"&payrollState=Editable", "&skipCount=1&maxResultCount=1", "&sorting=department%20desc",
			"&sorting=present%20asc&skipCount=1&maxResultCount=1"
		})
		{
			var detail = (await Client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>($"{query}{filter}&includeDays=true", JsonOptions))!;
			var compact = (await Client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>($"{query}{filter}&includeDays=false", JsonOptions))!;
			if (filter == "")
			{
				// Expansion must retain every dated policy, shift and edit decision from the full read.
				var expansion = await Client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>(
					$"{query}&employeeId={joining.Id}&includeDays=true&maxResultCount=1", JsonOptions);
				JsonSerializer.Serialize(expansion!.Items.Single())
					.ShouldBe(JsonSerializer.Serialize(detail.Items.Single(x => x.EmployeeId == joining.Id)));
				compact.TotalCount.ShouldBe(3);
				compact.Items.Single(x => x.EmployeeId == joining.Id).RecordedDays.ShouldBe(31);
				compact.Items.Single(x => x.EmployeeId == joining.Id).MissingPunch.ShouldBe(1);
				compact.Items.Single(x => x.EmployeeId == manual.Id).MissingPunch.ShouldBe(0);
				compact.Summary.Absent.ShouldBe(1);
				compact.Summary.HalfDay.ShouldBe(1);
			}
			foreach (var item in detail.Items) item.Days = [];
			JsonSerializer.Serialize(compact).ShouldBe(JsonSerializer.Serialize(detail), filter);
		}
	}

	[Fact]
	public async Task Grouped_summary_should_match_daily_rows_and_only_match_the_remarked_date()
	{
		var day = SeededAttendanceCalendar.WorkingDay;
		var marker = $"Batch{Guid.NewGuid():N}";
		var employee = await CreateActiveRegisterEmployeeAsync(marker,
			dateOfJoining: day.ToDateTime(TimeOnly.MinValue).AddDays(-5));
		await SeedAttendanceAsync(employee.Id, day, EmployeeTestHelper.DefaultMediumStageId,
			timeIn: new TimeOnly(9, 0), timeOut: new TimeOnly(17, 0), remarks: "Training session");
		var query = $"{RegisterUrl}/grouped?employeeId={employee.Id}&startDate={day.AddDays(-1):yyyy-MM-dd}&endDate={day.AddDays(1):yyyy-MM-dd}";
		var expanded = (await Client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>($"{query}&includeDays=true", JsonOptions))!;
		var compact = (await Client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>($"{query}&includeDays=false&search={marker}", JsonOptions))!;
		expanded.Items.Single().Days.Select(row => row.AttendanceDate).ShouldBe(
			Enumerable.Range(-1, 3).Select(offset => day.AddDays(offset).ToString("yyyy-MM-dd")));
		compact.Items.Single().Days.ShouldBeEmpty();
		compact.Items.Single().RecordedDays.ShouldBe(3);
		JsonSerializer.Serialize(compact.Summary).ShouldBe(JsonSerializer.Serialize(expanded.Summary));
		var byRemark = (await Client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>($"{query}&includeDays=false&search=TRAINING", JsonOptions))!;
		byRemark.Items.Single().RecordedDays.ShouldBe(1);
		byRemark.Summary.Present.ShouldBe(1);
		byRemark.Summary.NotMarked.ShouldBe(0);
	}

	[Theory]
	[InlineData("adjust", """{"inPunchEdit":{"operation":"replace","value":"not a punch"},"outPunchEdit":{"operation":"keep"}}""")]
	[InlineData("bulk-adjust", """{"inPunchEdit":{"operation":"clear"}}""")]
	[InlineData("bulk-adjust", """{"inTime":null,"inPunchEdit":{"operation":"clear"},"outPunchEdit":{"operation":"keep"}}""")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Explicit_Adjust_Should_Reject_Invalid_Wire_Shape_Before_Processing_Targets(string route, string punchPayload)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var id = Guid.NewGuid();
		var request = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(punchPayload)!;
		request[route == "adjust" ? "attendanceId" : "attendanceIds"] = route == "adjust"
			? JsonSerializer.SerializeToElement(id) : JsonSerializer.SerializeToElement(new[] { id });

		using var response = await Client.PostAsJsonAsync($"{RegisterUrl}/{route}", request, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await response.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.AttendancePunchEditInvalid);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Explicit_Adjust_Should_Skip_Wrong_School_Date_Without_Canonical_Adoption()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var date = SeededAttendanceCalendar.WorkingDay;
		var employee = await CreateActiveRegisterEmployeeAsync($"RegDatedReplace{Guid.NewGuid():N}",
			dateOfJoining: date.ToDateTime(TimeOnly.MinValue).AddDays(-10));
		await AssignCapturePolicyAsync(employee.Id, date, AttendanceCaptureMode.ManualWithTime);
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var shift = await services.GetRequiredService<IRepository<EmployeeWorkShift, Guid>>().GetAsync(Factory.SeededShiftId);
			await services.GetRequiredService<IRepository<EmployeeShiftAssignment, Guid>>()
				.InsertAsync(new EmployeeShiftAssignment(Guid.NewGuid(), employee.Id, shift, date));
			await unit.CompleteAsync();
		}
		await SeedAttendanceAsync(employee.Id, date, EmployeeTestHelper.DefaultMediumStageId,
			timeIn: new TimeOnly(8, 0), timeOut: new TimeOnly(17, 0));
		var before = await GetAttendanceAsync(employee.Id, date);
		before.CanonicalPunchAdopted.ShouldBeNull();

		using var response = await Client.PostAsJsonAsync($"{RegisterUrl}/adjust", new
		{
			employeeId = employee.Id,
			attendanceDate = date.ToString("yyyy-MM-dd"),
			statusWire = "PRESENT",
			inPunchEdit = new { operation = "replace", value = $"{date.AddDays(1):yyyy-MM-dd}T09:00:00+05:30" },
			outPunchEdit = new { operation = "keep" }
		}, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var result = (await response.Content.ReadFromJsonAsync<AttendanceRegisterAdjustmentResult>(JsonOptions))!;
		result.SkippedCount.ShouldBe(1);
		result.Rows.Single().ReasonCode.ShouldBe(HRErrorCodes.AttendancePunchEditInvalid);
		(await GetAttendanceAsync(employee.Id, date)).TimeIn.ShouldBe(before.TimeIn);
	}

	[Theory]
	[InlineData("adjust")]
	[InlineData("bulk-adjust")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Adjustment_Should_Not_Mark_Unrecorded_Staff_Present_When_Status_Is_Omitted(string action)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var date = SeededAttendanceCalendar.WorkingDay;
		var employee = await CreateActiveRegisterEmployeeAsync($"RegMissingStatus{Guid.NewGuid():N}",
			dateOfJoining: date.ToDateTime(TimeOnly.MinValue).AddDays(-10));
		await AssignCapturePolicyAsync(employee.Id, date, AttendanceCaptureMode.ManualStatus);
		var target = new { employeeId = employee.Id, attendanceDate = date.ToString("yyyy-MM-dd") };
		object request = action == "adjust" ? target : new { employeeDates = new[] { target } };

		var response = await Client.PostAsJsonAsync($"{RegisterUrl}/{action}", request, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await response.Content.ReadAsStringAsync()).ShouldContain("statusWire", Case.Insensitive);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Bulk_Adjust_Should_Create_Unmarked_Attendance_Using_Employee_Dates_Only()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var attendanceDate = SeededAttendanceCalendar.WorkingDay;
		var employee = await CreateActiveRegisterEmployeeAsync($"RegUnmarkedBulk{Guid.NewGuid():N}",
			dateOfJoining: attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(-10));
		await AssignCapturePolicyAsync(employee.Id, attendanceDate, AttendanceCaptureMode.ManualStatus);

		var response = await Client.PostAsJsonAsync($"{RegisterUrl}/bulk-adjust", new AttendanceRegisterBulkAdjustRequest
		{
			EmployeeDates = [new EmployeeDateInput
			{
				EmployeeId = employee.Id,
				AttendanceDate = attendanceDate.ToString("yyyy-MM-dd")
			}],
			StatusWire = "PRESENT",
			Reason = "Mark previously unmarked attendance"
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var result = await response.Content.ReadFromJsonAsync<AttendanceRegisterAdjustmentResult>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize adjustment result.");
		result.UpdatedCount.ShouldBe(1);
		result.SkippedCount.ShouldBe(0);
		result.Rows.Single().EmployeeId.ShouldBe(employee.Id);
		var attendance = await GetAttendanceAsync(employee.Id, attendanceDate);
		attendance.StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);
		attendance.Source.ShouldBe(AttendanceRecordSource.Correction);
		attendance.TimeIn.ShouldBeNull();
		attendance.TimeOut.ShouldBeNull();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Multi_Division_Register_Should_Compose_Staff_Group_Search_Paging_And_Reset()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var organizations = await SeedRegisterAcademicOrganizationsAsync();
		var marker = $"RegisterMulti{Guid.NewGuid():N}";
		var date = DateTime.UtcNow.Date.AddDays(-1);
		var first = await CreateActiveRegisterEmployeeAsync($"{marker}A", dateOfJoining: date.AddDays(-10));
		var second = await CreateActiveRegisterEmployeeAsync($"{marker}B", dateOfJoining: date.AddDays(-10));
		var unassigned = await CreateActiveRegisterEmployeeAsync($"{marker}C", dateOfJoining: date.AddDays(-10));
		foreach (var id in new[] { first.Id, second.Id, unassigned.Id })
		{
			await ClearEmployeeOrganizationAssignmentsAsync(id);
		}
		await AssignEmployeeToStageAsync(first.Id, organizations.CurrentYearStageId);
		await AssignEmployeeToStageAsync(second.Id, organizations.OtherYearStageId);
		var baseline = $"{RegisterUrl}/grouped?startDate={date:yyyy-MM-dd}&endDate={date:yyyy-MM-dd}&search={marker}&sorting=employeeName%20asc";
		var divisions = $"&educationMediumStageIds[0]={organizations.CurrentYearStageId}&educationMediumStageIds[1]={organizations.OtherYearStageId}";
		async Task<GroupedAttendanceRegisterResponse> Read(string suffix)
		{
			var response = await Client.GetAsync(baseline + suffix);
			response.StatusCode.ShouldBe(HttpStatusCode.OK);
			return (await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions))!;
		}
		var pageOne = await Read(divisions + "&employeeGroup=Teaching&maxResultCount=1");
		pageOne.TotalCount.ShouldBe(2);
		pageOne.Items.Single().EmployeeId.ShouldBe(first.Id);
		var pageTwo = await Read(divisions + "&employeeGroup=Teaching&maxResultCount=1&skipCount=1");
		pageTwo.Items.Single().EmployeeId.ShouldBe(second.Id);
		(await Read(divisions + $"&employeeId={second.Id}&employeeGroup=Teaching")).TotalCount.ShouldBe(1);
		(await Read(divisions + $"&employeeId={unassigned.Id}")).TotalCount.ShouldBe(0);
		(await Read(divisions + "&department=NoSuchSyntheticDepartment")).Items.ShouldBeEmpty();
		(await Read("")).TotalCount.ShouldBe(3);
		var scopedUser = Guid.NewGuid();
		await EnsureUserHasStageScopeAsync(scopedUser, organizations.CurrentYearStageId);
		using var scopedClient = CreateClientAs(scopedUser);
		scopedClient.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_AttendanceTracking.View);
		var denied = await scopedClient.GetAsync(baseline + divisions);
		await denied.ShouldRejectAsync("HR:Attendance:020306", HttpStatusCode.Forbidden);
		(await denied.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.TakeAttendanceMediumStageOutOfScope);

		var tableQuery = new HrOperationalTableQueryRequest
		{
			Table = "hr-attendance-register",
			Query = JsonSerializer.SerializeToElement(new
			{
				startDate = $"{date:yyyy-MM-dd}",
				endDate = $"{date:yyyy-MM-dd}",
				search = marker,
				educationMediumStageIds = new[] { organizations.CurrentYearStageId, organizations.OtherYearStageId },
				employeeGroup = "Teaching",
				sorting = "employeeName asc"
			}),
			Offset = 1,
			Size = 1
		};
		async Task<GroupedAttendanceRegisterResponse> ReadTable()
		{
			using var response = await Client.PostAsJsonAsync("/api/hr/table-query", tableQuery, JsonOptions);
			response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
			return (await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions))!;
		}
		var unfilteredTable = await ReadTable();
		unfilteredTable.TotalCount.ShouldBe(2);
		unfilteredTable.Items.Single().EmployeeId.ShouldBe(second.Id);
		var beforeCriteria = JsonSerializer.Serialize(unfilteredTable.Summary);
		beforeCriteria.ShouldBe(JsonSerializer.Serialize(pageTwo.Summary));

		tableQuery.Criteria = new() { Sorts = [new() { Column = "employeeName", Direction = "desc" }] };
		var sortedTable = await ReadTable();
		sortedTable.TotalCount.ShouldBe(2);
		sortedTable.Items.Single().EmployeeId.ShouldBe(first.Id);
		sortedTable.Items.Single().Days.Single().AttendanceDate.ShouldBe($"{date:yyyy-MM-dd}");
		JsonSerializer.Serialize(sortedTable.Summary).ShouldBe(beforeCriteria);

		using var deniedClient = Factory.CreateClient();
		deniedClient.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.HR.Reports.Export);
		using var deniedTable = await deniedClient.PostAsJsonAsync("/api/hr/table-query", tableQuery, JsonOptions);
		deniedTable.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Theory]
	[MemberData(nameof(SeededAttendanceCalendar.Holidays), MemberType = typeof(SeededAttendanceCalendar))]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Register_Should_Mark_Holiday_Attendance_As_Non_Editable(DateTime date, string holiday)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var marker = $"RegHoliday{Guid.NewGuid():N}";
		var holidayDate = DateOnly.FromDateTime(date);
		var employee = await CreateActiveRegisterEmployeeAsync(marker,
			dateOfJoining: holidayDate.ToDateTime(TimeOnly.MinValue).AddDays(-1));
		await SeedAttendanceAsync(employee.Id, holidayDate, EmployeeTestHelper.DefaultMediumStageId);

		var response = await Client.GetAsync(
			$"{RegisterUrl}?startDate={holidayDate:yyyy-MM-dd}&endDate={holidayDate:yyyy-MM-dd}&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<AttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize register response.");
		var row = payload.Items.Single(x => x.EmployeeId == employee.Id);

		row.IsHoliday.ShouldBeTrue();
		row.HolidayName.ShouldNotBeNull();
		row.HolidayName.ShouldContain(holiday);
		row.HolidayReason.ShouldNotBeNull();
		row.HolidayReason.ShouldContain("Holiday:");
		row.CanEdit.ShouldBeFalse();
		row.LockReason.ShouldNotBeNull();
		row.LockReason.ShouldContain("Holiday:");
		payload.Summary.Holiday.ShouldBeGreaterThanOrEqualTo(1);

		var summary = await Client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>(
			$"{RegisterUrl}/grouped?startDate={holidayDate:yyyy-MM-dd}&endDate={holidayDate:yyyy-MM-dd}&employeeId={employee.Id}&includeDays=false",
			JsonOptions);
		var staff = summary!.Items.Single();
		staff.Days.ShouldBeEmpty();
		staff.Holiday.ShouldBe(1);
		staff.Editable.ShouldBe(0);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Register_Should_Not_Block_Removed_WorkCalendar_Holiday()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var marker = $"RegRemovedHoliday{Guid.NewGuid():N}";
		var holidayDate = SeededAttendanceCalendar.LongHoliday(EmployeeTestHelper.SchoolToday).Date;
		var snapshots = await SetDefaultAttendanceCalendarHolidayIncludedAsync(holidayDate, isIncluded: false);
		snapshots.ShouldNotBeEmpty("The seeded default attendance calendar must contain the holiday snapshot being removed.");

		try
		{
			var employee = await CreateActiveRegisterEmployeeAsync(marker,
				dateOfJoining: holidayDate.ToDateTime(TimeOnly.MinValue).AddDays(-1));

			var response = await Client.GetAsync(
				$"{RegisterUrl}?startDate={holidayDate:yyyy-MM-dd}&endDate={holidayDate:yyyy-MM-dd}&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
			response.StatusCode.ShouldBe(HttpStatusCode.OK);

			var payload = await response.Content.ReadFromJsonAsync<AttendanceRegisterResponse>(JsonOptions)
				?? throw new InvalidOperationException("Failed to deserialize register response.");
			var row = payload.Items.Single(x => x.EmployeeId == employee.Id);

			row.IsHoliday.ShouldBeFalse();
			row.HolidayName.ShouldBeNull();
			row.CanEdit.ShouldBeTrue();
			(row.LockReason ?? string.Empty).ShouldNotContain("Holiday:");
			payload.Summary.Holiday.ShouldBe(0);
		}
		finally
		{
			await RestoreWorkCalendarHolidaySnapshotsAsync(snapshots);
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Bulk_Adjust_Should_Skip_Holiday_Attendance_Rows()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var marker = $"RegHolidayBulk{Guid.NewGuid():N}";
		var holidayDate = SeededAttendanceCalendar.LongHoliday(EmployeeTestHelper.SchoolToday).Date;
		var employee = await CreateActiveRegisterEmployeeAsync(marker,
			dateOfJoining: holidayDate.ToDateTime(TimeOnly.MinValue).AddDays(-1));
		await SeedAttendanceAsync(employee.Id, holidayDate, EmployeeTestHelper.DefaultMediumStageId);

		var registerResponse = await Client.GetAsync(
			$"{RegisterUrl}?startDate={holidayDate:yyyy-MM-dd}&endDate={holidayDate:yyyy-MM-dd}&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		registerResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var register = await registerResponse.Content.ReadFromJsonAsync<AttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize register response.");
		var row = register.Items.Single(x => x.EmployeeId == employee.Id);
		row.AttendanceId.ShouldNotBeNull();

		var adjustResponse = await Client.PostAsJsonAsync($"{RegisterUrl}/bulk-adjust", new AttendanceRegisterBulkAdjustRequest
		{
			AttendanceIds = [row.AttendanceId!.Value],
			StatusWire = "ABSENT",
			Reason = "Holiday bulk adjust should skip"
		}, JsonOptions);
		adjustResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var result = await adjustResponse.Content.ReadFromJsonAsync<AttendanceRegisterAdjustmentResult>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize adjustment result.");
		result.UpdatedCount.ShouldBe(0);
		result.SkippedCount.ShouldBe(1);
		var skippedRow = result.Rows.Single();
		skippedRow.Reason.ShouldNotBeNull();
		skippedRow.Reason.ShouldContain("Holiday:");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Register_Should_Not_Count_Manual_Status_Present_Without_Punch_As_Missing_Punch()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var marker = $"RegManualStatus{Guid.NewGuid():N}";
		var attendanceDate = SeededAttendanceCalendar.WorkingDay;
		var employee = await CreateActiveRegisterEmployeeAsync(marker,
			dateOfJoining: attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(-10));
		await AssignCapturePolicyAsync(employee.Id, attendanceDate, AttendanceCaptureMode.ManualStatus);
		await SeedAttendanceAsync(employee.Id, attendanceDate, EmployeeTestHelper.DefaultMediumStageId);

		var response = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={attendanceDate:yyyy-MM-dd}&endDate={attendanceDate:yyyy-MM-dd}&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");
		var group = payload.Items.Single(x => x.EmployeeId == employee.Id);

		group.Days.Single().CaptureMode.ShouldBe("manual_status");
		group.MissingPunch.ShouldBe(0);
		group.HasExceptions.ShouldBeFalse();
		payload.Summary.MissingPunch.ShouldBe(0);

		var filterResponse = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={attendanceDate:yyyy-MM-dd}&endDate={attendanceDate:yyyy-MM-dd}&exceptionFilter=MissingPunch&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		filterResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var filtered = await filterResponse.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");
		filtered.TotalCount.ShouldBe(0);
		filtered.Items.ShouldBeEmpty();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Register_Should_Not_Count_Manual_Status_Csv_Or_Integration_Raw_Punches_As_Missing_Punch()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var marker = $"RegManualRaw{Guid.NewGuid():N}";
		var attendanceDate = SeededAttendanceCalendar.WorkingDay;
		var csvEmployee = await CreateActiveRegisterEmployeeAsync($"{marker}Csv",
			dateOfJoining: attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(-10));
		var integrationEmployee = await CreateActiveRegisterEmployeeAsync($"{marker}Integration",
			dateOfJoining: attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(-10));
		await AssignCapturePolicyAsync(csvEmployee.Id, attendanceDate, AttendanceCaptureMode.ManualStatus);
		await AssignCapturePolicyAsync(integrationEmployee.Id, attendanceDate, AttendanceCaptureMode.ManualStatus);
		await SeedAttendanceAsync(
			csvEmployee.Id,
			attendanceDate,
			EmployeeTestHelper.DefaultMediumStageId,
			AttendanceRecordSource.CsvImport,
			new TimeOnly(9, 0),
			new TimeOnly(17, 30));
		await SeedAttendanceAsync(
			integrationEmployee.Id,
			attendanceDate,
			EmployeeTestHelper.DefaultMediumStageId,
			AttendanceRecordSource.Integration,
			new TimeOnly(9, 5),
			new TimeOnly(17, 35));

		var response = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={attendanceDate:yyyy-MM-dd}&endDate={attendanceDate:yyyy-MM-dd}&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");

		payload.Summary.MissingPunch.ShouldBe(0);
		payload.Items.Count.ShouldBe(2);
		payload.Items.ShouldAllBe(x => x.MissingPunch == 0 && !x.HasExceptions);
		var csvRow = payload.Items.Single(x => x.EmployeeId == csvEmployee.Id).Days.Single();
		csvRow.Source.ShouldBe("csv_import");
		csvRow.InTime.ShouldNotBeNull();
		csvRow.OutTime.ShouldNotBeNull();
		var integrationRow = payload.Items.Single(x => x.EmployeeId == integrationEmployee.Id).Days.Single();
		integrationRow.Source.ShouldBe("integration");
		integrationRow.InTime.ShouldNotBeNull();
		integrationRow.OutTime.ShouldNotBeNull();

		var filterResponse = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={attendanceDate:yyyy-MM-dd}&endDate={attendanceDate:yyyy-MM-dd}&exceptionFilter=MissingPunch&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		filterResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var filtered = await filterResponse.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");
		filtered.TotalCount.ShouldBe(0);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Adjust_Should_Strip_Times_For_Manual_Status_Policy()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var marker = $"RegManualStatusAdjust{Guid.NewGuid():N}";
		var attendanceDate = SeededAttendanceCalendar.WorkingDay;
		var employee = await CreateActiveRegisterEmployeeAsync(marker,
			dateOfJoining: attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(-10));
		await AssignCapturePolicyAsync(employee.Id, attendanceDate, AttendanceCaptureMode.ManualStatus);

		var adjustResponse = await Client.PostAsJsonAsync($"{RegisterUrl}/adjust", new AttendanceRegisterAdjustRequest
		{
			EmployeeId = employee.Id,
			AttendanceDate = attendanceDate.ToString("yyyy-MM-dd"),
			StatusWire = "PRESENT",
			InTime = "09:00:00",
			OutTime = "17:00:00",
			Reason = "Manual status adjustment should strip time"
		}, JsonOptions);
		adjustResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var attendance = await GetAttendanceAsync(employee.Id, attendanceDate);
		attendance.TimeIn.ShouldBeNull();
		attendance.TimeOut.ShouldBeNull();
		attendance.Source.ShouldBe(AttendanceRecordSource.Correction);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Adjust_Should_Reject_Timestamp_AttendanceDate()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var employee = await CreateActiveRegisterEmployeeAsync($"RegTimestampAdjust{Guid.NewGuid():N}");

		var adjustResponse = await Client.PostAsJsonAsync($"{RegisterUrl}/adjust", new AttendanceRegisterAdjustRequest
		{
			EmployeeId = employee.Id,
			AttendanceDate = "2026-04-17T22:15:34-07:00",
			StatusWire = "PRESENT",
			InTime = "09:00:00",
			OutTime = "17:00:00",
			Reason = "Timestamp date should be rejected"
		}, JsonOptions);

		adjustResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var payload = await adjustResponse.Content.ReadAsStringAsync();
		payload.ShouldContain(HRErrorCodes.AttendanceInvalidDateFormat);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Grouped_Register_Should_Reject_Timestamp_Date_Range()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var response = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate=2026-04-17T22:15:34-07:00&endDate=2026-04-17&skipCount=0&maxResultCount=50");

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var payload = await response.Content.ReadAsStringAsync();
		payload.ShouldContain(HRErrorCodes.AttendanceInvalidDateFormat);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Grouped_Register_Should_Count_Missing_Punch_For_Time_Based_Policies()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var marker = $"RegTimePunch{Guid.NewGuid():N}";
		var attendanceDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));
		var manualTimeEmployee = await CreateActiveRegisterEmployeeAsync($"{marker}ManualTime",
			dateOfJoining: attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(-10));
		var integratedEmployee = await CreateActiveRegisterEmployeeAsync($"{marker}Integrated",
			dateOfJoining: attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(-10));
		await AssignCapturePolicyAsync(manualTimeEmployee.Id, attendanceDate, AttendanceCaptureMode.ManualWithTime);
		await AssignCapturePolicyAsync(integratedEmployee.Id, attendanceDate, AttendanceCaptureMode.Integrated);
		await SeedAttendanceAsync(manualTimeEmployee.Id, attendanceDate, EmployeeTestHelper.DefaultMediumStageId);
		await SeedAttendanceAsync(integratedEmployee.Id, attendanceDate, EmployeeTestHelper.DefaultMediumStageId);

		var response = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={attendanceDate:yyyy-MM-dd}&endDate={attendanceDate:yyyy-MM-dd}&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");

		payload.Summary.MissingPunch.ShouldBe(2);
		payload.Items.Single(x => x.EmployeeId == manualTimeEmployee.Id).MissingPunch.ShouldBe(1);
		payload.Items.Single(x => x.EmployeeId == integratedEmployee.Id).MissingPunch.ShouldBe(1);

		var filterResponse = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={attendanceDate:yyyy-MM-dd}&endDate={attendanceDate:yyyy-MM-dd}&exceptionFilter=MissingPunch&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		filterResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var filtered = await filterResponse.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");
		filtered.TotalCount.ShouldBe(2);
		filtered.Items.Select(x => x.EmployeeId).ShouldBe([manualTimeEmployee.Id, integratedEmployee.Id], ignoreOrder: true);

		var summary = await ReadFilteredRegisterAsync(includeDays: false);
		var detailed = await ReadFilteredRegisterAsync(includeDays: true);
		summary.Summary.MissingPunch.ShouldBe(detailed.Summary.MissingPunch);
		summary.Items.Count.ShouldBe(2);
		summary.Items.ShouldAllBe(row => row.MissingPunch == 1 && row.Days.Count == 0);

		async Task<GroupedAttendanceRegisterResponse> ReadFilteredRegisterAsync(bool includeDays)
		{
			using var response = await Client.PostAsJsonAsync("/api/hr/table-query", new
			{
				table = "hr-attendance-register",
				offset = 0,
				size = 50,
				query = new { startDate = attendanceDate.ToString("yyyy-MM-dd"), endDate = attendanceDate.ToString("yyyy-MM-dd"), includeDays },
				criteria = new { filters = new[] { new { column = "employeeName", type = "contains", value = marker } } }
			}, JsonOptions);
			response.StatusCode.ShouldBe(HttpStatusCode.OK);
			return (await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions))!;
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Grouped_Register_Should_Count_All_Scoped_Employees_Including_NotMarked()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var marker = $"RegCount{Guid.NewGuid():N}";
		var attendanceDate = SeededAttendanceCalendar.WorkingDay.ToDateTime(TimeOnly.MinValue);
		var startEnd = attendanceDate.ToString("yyyy-MM-dd");
		var presentEmployee = await CreateActiveRegisterEmployeeAsync($"{marker}Present", dateOfJoining: attendanceDate.AddDays(-10));
		var absentEmployee = await CreateActiveRegisterEmployeeAsync($"{marker}Absent", dateOfJoining: attendanceDate.AddDays(-10));
		var notMarkedEmployee = await CreateActiveRegisterEmployeeAsync($"{marker}NotMarked", dateOfJoining: attendanceDate.AddDays(-10));
		await EmployeeTestHelper.SetWorkShiftForTestAsync(Factory, presentEmployee.Id, EmployeeTestHelper.DefaultShiftId,
			DateOnly.FromDateTime(attendanceDate));

		var day = DateOnly.FromDateTime(attendanceDate);
		await SeedAttendanceAsync(presentEmployee.Id, day, EmployeeTestHelper.DefaultMediumStageId,
			timeIn: new TimeOnly(9, 0), timeOut: new TimeOnly(17, 0));
		await SeedAttendanceAsync(absentEmployee.Id, day, EmployeeTestHelper.DefaultMediumStageId,
			status: EmployeeAttendanceStatusType.FullDayLeave);

		var response = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={startEnd}&endDate={startEnd}&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");

		payload.TotalCount.ShouldBe(3);
		payload.Items.Count.ShouldBe(3);
		payload.Summary.StaffCount.ShouldBe(3);
		payload.Summary.Present.ShouldBe(1);
		payload.Summary.Absent.ShouldBe(1);
		payload.Summary.NotMarked.ShouldBe(1);

		var notMarked = payload.Items.Single(x => x.EmployeeId == notMarkedEmployee.Id).Days.Single();
		notMarked.Status.ShouldBe(AttendanceRegisterStatus.NotMarked);
		notMarked.IsMarked.ShouldBeFalse();
		notMarked.AttendanceId.ShouldBeNull();
		notMarked.CanEdit.ShouldBeTrue();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Grouped_Register_Should_Fallback_When_Employee_Policy_Assignment_Is_Broken()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var marker = $"RegBrokenPolicy{Guid.NewGuid():N}";
		var attendanceDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));
		var healthyEmployee = await CreateActiveRegisterEmployeeAsync($"{marker}Healthy",
			dateOfJoining: attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(-10));
		var brokenEmployee = await CreateActiveRegisterEmployeeAsync($"{marker}Broken",
			dateOfJoining: attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(-10));
		await SeedAttendanceAsync(healthyEmployee.Id, attendanceDate, EmployeeTestHelper.DefaultMediumStageId);
		await SeedAttendanceAsync(brokenEmployee.Id, attendanceDate, EmployeeTestHelper.DefaultMediumStageId);
		await AssignBrokenEmployeePolicyAsync(brokenEmployee.Id, attendanceDate);

		var response = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={attendanceDate:yyyy-MM-dd}&endDate={attendanceDate:yyyy-MM-dd}&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");
		var brokenDay = payload.Items.Single(x => x.EmployeeId == brokenEmployee.Id).Days.Single();

		payload.TotalCount.ShouldBe(2);
		brokenDay.Status.ShouldBe(AttendanceRegisterStatus.Present);
		brokenDay.CaptureMode.ShouldBe("integrated");
		payload.Items.Single(x => x.EmployeeId == healthyEmployee.Id).Days.Single().Status.ShouldBe(AttendanceRegisterStatus.Present);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Adjust_Should_Create_Attendance_For_Unlocked_NotMarked_Row()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var marker = $"RegCreate{Guid.NewGuid():N}";
		var attendanceDate = SeededAttendanceCalendar.WorkingDay.ToDateTime(TimeOnly.MinValue);
		var startEnd = attendanceDate.ToString("yyyy-MM-dd");
		var employee = await CreateActiveRegisterEmployeeAsync(marker, dateOfJoining: attendanceDate.AddDays(-10));
		await AssignCapturePolicyAsync(employee.Id, SeededAttendanceCalendar.WorkingDay, AttendanceCaptureMode.ManualWithTime);
		await EmployeeTestHelper.SetWorkShiftForTestAsync(Factory, employee.Id, EmployeeTestHelper.DefaultShiftId, SeededAttendanceCalendar.WorkingDay);

		var registerResponse = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={startEnd}&endDate={startEnd}&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		registerResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var register = await registerResponse.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");

		var notMarked = register.Items.Single(x => x.EmployeeId == employee.Id).Days.Single();
		notMarked.Status.ShouldBe(AttendanceRegisterStatus.NotMarked);
		notMarked.AttendanceId.ShouldBeNull();
		notMarked.CanEdit.ShouldBeTrue();

		var adjustResponse = await Client.PostAsJsonAsync($"{RegisterUrl}/adjust", new AttendanceRegisterAdjustRequest
		{
			EmployeeId = employee.Id,
			AttendanceDate = startEnd,
			StatusWire = "PRESENT",
			InTime = "09:00:00",
			OutTime = "17:00:00",
			Reason = "Mark missing register day"
		}, JsonOptions);
		adjustResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var result = await adjustResponse.Content.ReadFromJsonAsync<AttendanceRegisterAdjustmentResult>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize adjustment result.");
		result.UpdatedCount.ShouldBe(1, result.Rows.Single().ReasonCode ?? result.Rows.Single().Reason);
		result.SkippedCount.ShouldBe(0);
		result.Rows.Single().EmployeeId.ShouldBe(employee.Id);

		var afterResponse = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={startEnd}&endDate={startEnd}&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		afterResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var after = await afterResponse.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");
		var marked = after.Items.Single(x => x.EmployeeId == employee.Id).Days.Single();
		marked.Status.ShouldBe(AttendanceRegisterStatus.Present);
		marked.IsMarked.ShouldBeTrue();
		marked.AttendanceId.ShouldNotBeNull();
		marked.CanEdit.ShouldBeTrue();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Grouped_Register_Status_Filter_Should_Exclude_NotMarked_Rows()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var marker = $"RegStatus{Guid.NewGuid():N}";
		var attendanceDate = DateTime.UtcNow.AddDays(-1);
		var startEnd = attendanceDate.ToString("yyyy-MM-dd");
		var presentEmployee = await CreateActiveRegisterEmployeeAsync($"{marker}Present", dateOfJoining: attendanceDate.AddDays(-10));
		await CreateActiveRegisterEmployeeAsync($"{marker}NotMarked", dateOfJoining: attendanceDate.AddDays(-10));
		await EmployeeTestHelper.SetWorkShiftForTestAsync(Factory, presentEmployee.Id, EmployeeTestHelper.DefaultShiftId,
			DateOnly.FromDateTime(attendanceDate));

		await SeedAttendanceAsync(presentEmployee.Id, DateOnly.FromDateTime(attendanceDate), EmployeeTestHelper.DefaultMediumStageId,
			timeIn: new TimeOnly(9, 0), timeOut: new TimeOnly(17, 0));

		var response = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={startEnd}&endDate={startEnd}&status=Present&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");

		payload.TotalCount.ShouldBe(1);
		payload.Items.Single().EmployeeId.ShouldBe(presentEmployee.Id);
		payload.Summary.StaffCount.ShouldBe(1);
		payload.Summary.Present.ShouldBe(1);
		payload.Summary.NotMarked.ShouldBe(0);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Grouped_Register_Search_Should_Match_Attendance_Remarks()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var marker = $"RegRemark{Guid.NewGuid():N}";
		var attendanceDate = DateTime.UtcNow.AddDays(-1);
		var startEnd = attendanceDate.ToString("yyyy-MM-dd");
		var matchedEmployee = await CreateActiveRegisterEmployeeAsync("Remark Search Matched", dateOfJoining: attendanceDate.AddDays(-10));
		await CreateActiveRegisterEmployeeAsync("Remark Search Unmarked", dateOfJoining: attendanceDate.AddDays(-10));
		await EmployeeTestHelper.SetWorkShiftForTestAsync(Factory, matchedEmployee.Id, EmployeeTestHelper.DefaultShiftId,
			DateOnly.FromDateTime(attendanceDate));

		await SeedAttendanceAsync(matchedEmployee.Id, DateOnly.FromDateTime(attendanceDate), EmployeeTestHelper.DefaultMediumStageId,
			timeIn: new TimeOnly(9, 0), timeOut: new TimeOnly(17, 0), remarks: marker);

		var response = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={startEnd}&endDate={startEnd}&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");

		payload.TotalCount.ShouldBe(1);
		payload.Items.Single().EmployeeId.ShouldBe(matchedEmployee.Id);
		payload.Items.Single().Days.Single().Remarks.ShouldBe(marker);
		payload.Summary.StaffCount.ShouldBe(1);
		payload.Summary.NotMarked.ShouldBe(0);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Grouped_Register_Should_Include_New_Employee_After_Academic_Permission_Is_Saved()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var marker = $"RegAcademicPermission{Guid.NewGuid():N}";
		var attendanceDate = DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(-1));
		var employee = await CreateActiveRegisterEmployeeAsync(marker,
			dateOfJoining: attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(-10));

		var response = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={attendanceDate:yyyy-MM-dd}&endDate={attendanceDate:yyyy-MM-dd}&academicYearId={Factory.SeededAcademicYearId:D}&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");
		var day = payload.Items.Single(x => x.EmployeeId == employee.Id).Days.Single();

		payload.TotalCount.ShouldBe(1);
		payload.Summary.StaffCount.ShouldBe(1);
		payload.Summary.NotMarked.ShouldBe(1);
		day.Status.ShouldBe(AttendanceRegisterStatus.NotMarked);
		day.EducationMediumStageId.ShouldBe(EmployeeTestHelper.DefaultMediumStageId);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Grouped_Register_Should_Show_Take_Attendance_Data_When_AcademicYear_Filter_Is_Selected()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var marker = $"RegTakenYear{Guid.NewGuid():N}";
		var attendanceDate = DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(-1));
		var employee = await CreateActiveRegisterEmployeeAsync(marker,
			dateOfJoining: attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(-10));

		await SeedAttendanceAsync(employee.Id, attendanceDate, EmployeeTestHelper.DefaultMediumStageId);

		var response = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={attendanceDate:yyyy-MM-dd}&endDate={attendanceDate:yyyy-MM-dd}&academicYearId={Factory.SeededAcademicYearId:D}&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");
		var day = payload.Items.Single(x => x.EmployeeId == employee.Id).Days.Single();

		day.Status.ShouldBe(AttendanceRegisterStatus.Present);
		day.IsMarked.ShouldBeTrue();
		day.AttendanceId.ShouldNotBeNull();
		payload.Summary.Present.ShouldBe(1);
		payload.Summary.NotMarked.ShouldBe(0);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Grouped_Register_Should_Show_Attendance_With_Stale_Stage_When_AcademicYear_Filter_Is_Selected()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var seeded = await SeedRegisterAcademicOrganizationsAsync();
		var marker = $"RegYearScope{Guid.NewGuid():N}";
		var attendanceDate = DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(-1));
		var employee = await CreateActiveRegisterEmployeeAsync(marker,
			dateOfJoining: attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(-10));

		await AssignEmployeeToStageAsync(employee.Id, seeded.CurrentYearStageId);
		await AssignEmployeeToStageAsync(employee.Id, seeded.OtherYearStageId);
		await SeedAttendanceAsync(employee.Id, attendanceDate, seeded.OtherYearStageId);

		var response = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={attendanceDate:yyyy-MM-dd}&endDate={attendanceDate:yyyy-MM-dd}&academicYearId={seeded.AcademicYearId:D}&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");
		var day = payload.Items.Single(x => x.EmployeeId == employee.Id).Days.Single();

		day.Status.ShouldBe(AttendanceRegisterStatus.Present);
		day.IsMarked.ShouldBeTrue();
		day.AttendanceId.ShouldNotBeNull();
		day.EducationMediumStageId.ShouldBe(seeded.CurrentYearStageId);
		payload.Summary.Present.ShouldBe(1);
		payload.Summary.NotMarked.ShouldBe(0);

		var stageResponse = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={attendanceDate:yyyy-MM-dd}&endDate={attendanceDate:yyyy-MM-dd}&educationMediumStageId={seeded.CurrentYearStageId:D}&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		stageResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var stagePayload = await stageResponse.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");
		var stageDay = stagePayload.Items.Single(x => x.EmployeeId == employee.Id).Days.Single();

		stageDay.Status.ShouldBe(AttendanceRegisterStatus.Present);
		stageDay.IsMarked.ShouldBeTrue();
		stageDay.AttendanceId.ShouldNotBeNull();
		stageDay.EducationMediumStageId.ShouldBe(seeded.CurrentYearStageId);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Grouped_Register_Should_Show_Selected_Employee_When_AcademicYear_Assignment_Is_Missing()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var seeded = await SeedRegisterAcademicOrganizationsAsync();
		var marker = $"RegYearMissing{Guid.NewGuid():N}";
		var attendanceDate = DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(-1));
		var employee = await CreateActiveRegisterEmployeeAsync(marker,
			dateOfJoining: attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(-10));

		await AssignEmployeeToStageAsync(employee.Id, seeded.OtherYearStageId);
		await SeedAttendanceAsync(employee.Id, attendanceDate, seeded.OtherYearStageId);

		var response = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={attendanceDate:yyyy-MM-dd}&endDate={attendanceDate:yyyy-MM-dd}&academicYearId={seeded.AcademicYearId:D}&employeeId={employee.Id:D}&skipCount=0&maxResultCount=50");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");
		var day = payload.Items.Single(x => x.EmployeeId == employee.Id).Days.Single();

		payload.TotalCount.ShouldBe(1);
		day.Status.ShouldBe(AttendanceRegisterStatus.Present);
		day.IsMarked.ShouldBeTrue();
		day.AttendanceId.ShouldNotBeNull();
		payload.Summary.Present.ShouldBe(1);
		payload.Summary.NotMarked.ShouldBe(0);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Grouped_Register_Should_Include_Unassigned_Staff_When_All_Organizations_Selected()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var seeded = await SeedRegisterAcademicOrganizationsAsync();
		var marker = $"RegUnassignedAll{Guid.NewGuid():N}";
		var attendanceDate = SeededAttendanceCalendar.WorkingDay;
		var employee = await CreateActiveRegisterEmployeeAsync(marker,
			dateOfJoining: attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(-10));
		await ClearEmployeeOrganizationAssignmentsAsync(employee.Id);

		var response = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={attendanceDate:yyyy-MM-dd}&endDate={attendanceDate:yyyy-MM-dd}&academicYearId={seeded.AcademicYearId:D}&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");
		var group = payload.Items.Single(x => x.EmployeeId == employee.Id);
		var day = group.Days.Single();

		payload.TotalCount.ShouldBe(1);
		payload.Summary.StaffCount.ShouldBe(1);
		payload.Summary.NotMarked.ShouldBe(1);
		group.EducationMediumStageId.ShouldBeNull();
		day.EducationMediumStageId.ShouldBeNull();
		day.Status.ShouldBe(AttendanceRegisterStatus.NotMarked);
		day.IsMarked.ShouldBeFalse();
		day.CanEdit.ShouldBeTrue();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Grouped_Register_Should_Include_Staff_Assigned_Only_In_Other_AcademicYear_When_All_Organizations_Selected()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var seeded = await SeedRegisterAcademicOrganizationsAsync();
		var marker = $"RegUnassignedYear{Guid.NewGuid():N}";
		var attendanceDate = DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(-1));
		var employee = await CreateActiveRegisterEmployeeAsync(marker,
			dateOfJoining: attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(-10));
		await AssignEmployeeToStageAsync(employee.Id, seeded.OtherYearStageId);

		var response = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={attendanceDate:yyyy-MM-dd}&endDate={attendanceDate:yyyy-MM-dd}&academicYearId={seeded.AcademicYearId:D}&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");
		var group = payload.Items.Single(x => x.EmployeeId == employee.Id);
		var day = group.Days.Single();

		payload.TotalCount.ShouldBe(1);
		payload.Summary.StaffCount.ShouldBe(1);
		group.EducationMediumStageId.ShouldBeNull();
		day.EducationMediumStageId.ShouldBeNull();
		day.Status.ShouldBe(AttendanceRegisterStatus.NotMarked);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Grouped_Register_Should_Exclude_Unassigned_Staff_When_Specific_Organization_Selected()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var seeded = await SeedRegisterAcademicOrganizationsAsync();
		var marker = $"RegUnassignedSpecific{Guid.NewGuid():N}";
		var attendanceDate = DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(-1));
		var employee = await CreateActiveRegisterEmployeeAsync(marker,
			dateOfJoining: attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(-10));
		await ClearEmployeeOrganizationAssignmentsAsync(employee.Id);

		var response = await Client.GetAsync(
			$"{RegisterUrl}/grouped?startDate={attendanceDate:yyyy-MM-dd}&endDate={attendanceDate:yyyy-MM-dd}&academicYearId={seeded.AcademicYearId:D}&educationMediumStageId={seeded.CurrentYearStageId:D}&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");

		payload.TotalCount.ShouldBe(0);
		payload.Items.ShouldBeEmpty();
		payload.Summary.StaffCount.ShouldBe(0);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Grouped_Register_Should_Only_Return_Employees_In_UserScope_Stage(bool includeDays)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var seeded = await SeedRegisterAcademicOrganizationsAsync();
		var marker = $"RegScope{Guid.NewGuid():N}";
		var attendanceDate = DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(-1));
		var inScopeEmployee = await CreateActiveRegisterEmployeeAsync($"{marker}In",
			dateOfJoining: attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(-10));
		var outOfScopeEmployee = await CreateActiveRegisterEmployeeAsync($"{marker}Out",
			dateOfJoining: attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(-10));

		await AssignEmployeeToStageAsync(inScopeEmployee.Id, seeded.CurrentYearStageId);
		await AssignEmployeeToStageAsync(outOfScopeEmployee.Id, seeded.OtherYearStageId);
		await SeedAttendanceAsync(inScopeEmployee.Id, attendanceDate, seeded.CurrentYearStageId);
		await SeedAttendanceAsync(outOfScopeEmployee.Id, attendanceDate, seeded.OtherYearStageId);

		var scopedUserId = Guid.NewGuid();
		await EnsureUserHasStageScopeAsync(scopedUserId, seeded.CurrentYearStageId);
		using var scopedClient = CreateClientAs(scopedUserId);
		scopedClient.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_AttendanceTracking.View);

		var query = $"{RegisterUrl}/grouped?startDate={attendanceDate:yyyy-MM-dd}&endDate={attendanceDate:yyyy-MM-dd}" +
			$"&search={Uri.EscapeDataString(marker)}&skipCount=0&maxResultCount=50&includeDays={includeDays}";
		var response = await scopedClient.GetAsync(query);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

		var payload = await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize grouped register response.");

		payload.TotalCount.ShouldBe(1);
		payload.Items.Single().EmployeeId.ShouldBe(inScopeEmployee.Id);
		payload.Items.Single().EducationMediumStageId.ShouldBe(seeded.CurrentYearStageId);
		if (includeDays) payload.Items.Single().Days.Single().EducationMediumStageId.ShouldBe(seeded.CurrentYearStageId);
		else payload.Items.Single().Days.ShouldBeEmpty();
		payload.Items.ShouldNotContain(x => x.EmployeeId == outOfScopeEmployee.Id);
		payload.Summary.StaffCount.ShouldBe(1);
		payload.Summary.Present.ShouldBe(1);

		var deniedResponse = await scopedClient.GetAsync($"{query}&educationMediumStageId={seeded.OtherYearStageId:D}");
		await deniedResponse.ShouldRejectAsync("HR:Attendance:020306", HttpStatusCode.Forbidden);
		var deniedList = await scopedClient.GetAsync(
			$"{query}&educationMediumStageIds[0]={seeded.CurrentYearStageId:D}&educationMediumStageIds[1]={seeded.OtherYearStageId:D}");
		await deniedList.ShouldRejectAsync("HR:Attendance:020306", HttpStatusCode.Forbidden);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task School_wide_register_rechecks_year_assignments_before_displaying_a_punch_stage(bool includeDays)
	{
		var day = SeededAttendanceCalendar.WorkingDay;
		var (employee, stages) = await SeedMultiStageAttendanceAsync(day);
		var query = $"{RegisterUrl}/grouped?employeeId={employee.Id}&startDate={day:yyyy-MM-dd}&endDate={day:yyyy-MM-dd}" +
			$"&academicYearId={stages.AcademicYearId}&includeDays={includeDays}";

		var before = (await Client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>(query, JsonOptions))!.Items.Single();
		before.EducationMediumStageId.ShouldBe(stages.CurrentYearStageId);
		before.EducationMediumStageName.ShouldBe(stages.CurrentYearStageName);
		if (includeDays)
		{
			var punch = Assert.Single(before.Days);
			punch.EducationMediumStageId.ShouldBe(stages.CurrentYearStageId);
			punch.EducationMediumStageName.ShouldBe(stages.CurrentYearStageName);
		}
		else before.Days.ShouldBeEmpty();

		await ClearEmployeeOrganizationAssignmentsAsync(employee.Id);
		await AssignEmployeeToStageAsync(employee.Id, stages.OtherYearStageId);

		var after = (await Client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>(query, JsonOptions))!.Items.Single();
		after.EmployeeId.ShouldBe(employee.Id);
		after.EducationMediumStageId.ShouldBeNull();
		after.EducationMediumStageName.ShouldBeNull();
		after.Present.ShouldBe(1);
		if (includeDays)
		{
			var punch = Assert.Single(after.Days);
			punch.EducationMediumStageId.ShouldBeNull();
			punch.EducationMediumStageName.ShouldBeNull();
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Multi_stage_employee_displays_only_a_stage_visible_to_the_register_reader()
	{
		var day = SeededAttendanceCalendar.WorkingDay;
		var (employee, stages) = await SeedMultiStageAttendanceAsync(day);

		var user = Guid.NewGuid();
		await EnsureUserHasStageScopeAsync(user, stages.CurrentYearStageId);
		using var scoped = CreateClientAs(user);
		scoped.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_AttendanceTracking.View);
		var query = $"?employeeId={employee.Id}&startDate={day:yyyy-MM-dd}&endDate={day:yyyy-MM-dd}";
		var grouped = $"{RegisterUrl}/grouped{query}";
		var unrestricted = await Client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>(grouped + "&includeDays=false", JsonOptions);
		unrestricted!.Items.Single().EducationMediumStageId.ShouldBe(stages.OtherYearStageId);
		var selectedYear = (await Client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>(
			$"{grouped}&academicYearId={stages.AcademicYearId}&includeDays=false", JsonOptions))!.Items.Single();
		selectedYear.EducationMediumStageId.ShouldBe(stages.CurrentYearStageId);
		selectedYear.EducationMediumStageName.ShouldBe(stages.CurrentYearStageName);
		using var denied = await scoped.GetAsync($"{grouped}&educationMediumStageId={stages.OtherYearStageId}");
		await denied.ShouldRejectAsync(HRErrorCodes.TakeAttendanceMediumStageOutOfScope, HttpStatusCode.Forbidden);

		foreach (var filter in new[]
		{
			$"&educationMediumStageId={stages.CurrentYearStageId}",
			$"&educationMediumStageIds[0]={stages.CurrentYearStageId}",
			""
		})
		{
			var flat = (await scoped.GetFromJsonAsync<AttendanceRegisterResponse>(RegisterUrl + query + filter, JsonOptions))!.Items.Single();
			var compact = (await scoped.GetFromJsonAsync<GroupedAttendanceRegisterResponse>(grouped + filter + "&includeDays=false", JsonOptions))!.Items.Single();
			var detail = (await scoped.GetFromJsonAsync<GroupedAttendanceRegisterResponse>(grouped + filter + "&includeDays=true", JsonOptions))!.Items.Single();
			compact.Present.ShouldBe(1);
			detail.Days.Single().IsMarked.ShouldBeTrue();
			new[] { flat.EducationMediumStageId, compact.EducationMediumStageId, detail.EducationMediumStageId,
				detail.Days.Single().EducationMediumStageId }.ShouldAllBe(id => id == stages.CurrentYearStageId);
			new[] { flat.EducationMediumStageName, compact.EducationMediumStageName, detail.EducationMediumStageName,
				detail.Days.Single().EducationMediumStageName }.ShouldAllBe(name => name == stages.CurrentYearStageName);
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Multi_stage_employee_retains_authorized_day_names_after_the_first_date()
	{
		var day = SeededAttendanceCalendar.WorkingDay;
		var (employee, stages) = await SeedMultiStageAttendanceAsync(day);
		await SeedAttendanceAsync(employee.Id, day.AddDays(1), stages.CurrentYearStageId);

		var group = (await Client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>(
			$"{RegisterUrl}/grouped?employeeId={employee.Id}&startDate={day:yyyy-MM-dd}&endDate={day.AddDays(1):yyyy-MM-dd}&includeDays=true",
			JsonOptions))!.Items.Single();
		group.EducationMediumStageId.ShouldBe(stages.OtherYearStageId);
		var later = group.Days.Single(row => row.EducationMediumStageId == stages.CurrentYearStageId);
		later.EducationMediumStageName.ShouldBe(stages.CurrentYearStageName);
	}

	private async Task<(PersonalInfoResponse Employee, RegisterAcademicOrganizations Stages)> SeedMultiStageAttendanceAsync(DateOnly day)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var stages = await SeedRegisterAcademicOrganizationsAsync();
		var employee = await CreateActiveRegisterEmployeeAsync($"Shared{Guid.NewGuid():N}", day.AddDays(-7).ToDateTime(TimeOnly.MinValue));
		await ClearEmployeeOrganizationAssignmentsAsync(employee.Id);
		await AssignEmployeeToStageAsync(employee.Id, stages.CurrentYearStageId);
		await AssignEmployeeToStageAsync(employee.Id, stages.OtherYearStageId);
		await SeedAttendanceAsync(employee.Id, day, stages.OtherYearStageId);
		return (employee, stages);
	}

	private async Task SeedAttendanceAsync(
		Guid employeeId,
		DateOnly attendanceDate,
		Guid? educationMediumStageId,
		AttendanceRecordSource source = AttendanceRecordSource.Manual,
		TimeOnly? timeIn = null,
		TimeOnly? timeOut = null,
		EmployeeAttendanceStatusType status = EmployeeAttendanceStatusType.Present,
		string remarks = "Register row")
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var attendanceRepository = scope.ServiceProvider.GetRequiredService<IRepository<EmployeeAttendance, Guid>>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			await attendanceRepository.InsertAsync(new EmployeeAttendance
			{
				TenantId = tenantId,
				EmployeeId = employeeId,
				AttendanceDate = attendanceDate,
				EducationMediumStageId = educationMediumStageId,
				StatusType = status,
				Source = source,
				TimeIn = timeIn.HasValue ? new DateTimeOffset(attendanceDate.ToDateTime(timeIn.Value), TimeSpan.Zero) : null,
				TimeOut = timeOut.HasValue ? new DateTimeOffset(attendanceDate.ToDateTime(timeOut.Value), TimeSpan.Zero) : null,
				Remarks = remarks
			}, autoSave: false);
			await uow.CompleteAsync();
		}
	}

	private async Task AssignBrokenEmployeePolicyAsync(Guid employeeId, DateOnly effectiveDate)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var academicYearRepository = scope.ServiceProvider.GetRequiredService<IAcademicYearRepository>();
		var assignmentRepository = scope.ServiceProvider.GetRequiredService<IRepository<HrPolicyAssignment, Guid>>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var targetDate = effectiveDate.ToDateTime(TimeOnly.MinValue);
			var academicYearQuery = await academicYearRepository.GetQueryableAsync();
			var academicYear = academicYearQuery.Single(x => x.StartDate <= targetDate && x.EndDate >= targetDate);

			await assignmentRepository.InsertAsync(new HrPolicyAssignment(
				Guid.NewGuid(),
				tenantId,
				academicYear.Id,
				HrPolicyAssignmentTargetType.Employee,
				employeeId.ToString("D"),
				null,
				Guid.NewGuid(),
				Guid.NewGuid(),
				null,
				targetDate.Date,
				null,
				true,
				priority: 500,
				assignmentReason: "Broken assignment regression test"), autoSave: false);
			await uow.CompleteAsync();
		}
	}

	private async Task<RegisterAcademicOrganizations> SeedRegisterAcademicOrganizationsAsync()
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var academicYearRepository = scope.ServiceProvider.GetRequiredService<IAcademicYearRepository>();
			var boardRepository = scope.ServiceProvider.GetRequiredService<IEducationBoardRepository>();
			var mediumRepository = scope.ServiceProvider.GetRequiredService<IEducationMediumRepository>();
			var stageRepository = scope.ServiceProvider.GetRequiredService<IEducationMediumStageRepository>();
			var academicYearManager = scope.ServiceProvider.GetRequiredService<AcademicYearManager>();
			var boardManager = scope.ServiceProvider.GetRequiredService<EducationBoardManager>();
			var mediumManager = scope.ServiceProvider.GetRequiredService<EducationMediumManager>();
			var stageManager = scope.ServiceProvider.GetRequiredService<EducationMediumStageManager>();

			var suffix = Guid.NewGuid().ToString("N")[..8];
			var academicYear = await academicYearManager.CreateAsync(
				$"RegYear-{suffix}",
				new DateTime(2035, 4, 1),
				new DateTime(2036, 3, 31));
			await academicYearRepository.InsertAsync(academicYear, autoSave: false);

			var otherYear = await academicYearManager.CreateAsync(
				$"RegOther-{suffix}",
				new DateTime(2036, 4, 1),
				new DateTime(2037, 3, 31));
			await academicYearRepository.InsertAsync(otherYear, autoSave: false);

			var board = await boardManager.CreateAsync(academicYear.Id, EducationBoardType.GSEB);
			await boardRepository.InsertAsync(board, autoSave: false);
			var otherBoard = await boardManager.CreateAsync(otherYear.Id, EducationBoardType.CBSE);
			await boardRepository.InsertAsync(otherBoard, autoSave: false);

			var medium = await mediumManager.CreateAsync(board.Id, $"Gujarati-{suffix}");
			await mediumRepository.InsertAsync(medium, autoSave: false);
			var otherMedium = await mediumManager.CreateAsync(otherBoard.Id, $"English-{suffix}");
			await mediumRepository.InsertAsync(otherMedium, autoSave: false);

			var stage = await stageManager.CreateAsync(medium.Id, $"Primary-{suffix}");
			await stageRepository.InsertAsync(stage, autoSave: false);
			var otherStage = await stageManager.CreateAsync(otherMedium.Id, $"Secondary-{suffix}");
			await stageRepository.InsertAsync(otherStage, autoSave: false);

			await uow.CompleteAsync();
			return new RegisterAcademicOrganizations(academicYear.Id, stage.Id, otherStage.Id, stage.Name);
		}
	}

	private async Task<PersonalInfoResponse> CreateActiveRegisterEmployeeAsync(string name, DateTime? dateOfJoining = null)
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, name, dateOfJoining: dateOfJoining);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		return employee;
	}

	private async Task EnsureUserHasStageScopeAsync(Guid userId, Guid stageId)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var scopeRepository = scope.ServiceProvider.GetRequiredService<IRepository<UserScopeAssignment, Guid>>();
		var users = scope.ServiceProvider.GetRequiredService<IIdentityUserRepository>();
		var userScopeService = scope.ServiceProvider.GetRequiredService<IUserScopeService>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			await users.InsertAsync(new IdentityUser(userId, $"attendance-{userId:N}", $"attendance-{userId:N}@example.invalid", tenantId));
			await scopeRepository.InsertAsync(
				new UserScopeAssignment(
					Guid.NewGuid(),
					tenantId,
					userId: userId,
					educationMediumStageId: stageId,
					description: "API regression test stage HR scope"),
				autoSave: false);
			await userScopeService.InvalidateUserScopeCacheAsync(userId);
			await uow.CompleteAsync();
		}
	}

	private sealed record RegisterAcademicOrganizations(
		Guid AcademicYearId,
		Guid CurrentYearStageId,
		Guid OtherYearStageId,
		string CurrentYearStageName);

	private async Task<List<WorkCalendarHolidaySnapshotState>> SetDefaultAttendanceCalendarHolidayIncludedAsync(
		DateOnly date,
		bool isIncluded)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var academicYearRepository = scope.ServiceProvider.GetRequiredService<IAcademicYearRepository>();
		var attendancePolicyRepository = scope.ServiceProvider.GetRequiredService<IRepository<AttendancePolicy, Guid>>();
		var holidayRepository = scope.ServiceProvider.GetRequiredService<IRepository<WorkCalendarHoliday, Guid>>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var targetDate = date.ToDateTime(TimeOnly.MinValue);
			var academicYearQuery = await academicYearRepository.GetQueryableAsync();
			var academicYear = academicYearQuery.Single(x => x.StartDate <= targetDate && x.EndDate >= targetDate);
			var attendanceQuery = await attendancePolicyRepository.GetQueryableAsync();
			var attendancePolicy = attendanceQuery.Single(x =>
				x.AcademicYearId == academicYear.Id &&
				x.Status == HrPolicyStatus.Active &&
				x.IsDefault);
			var holidayQuery = await holidayRepository.GetQueryableAsync();
			var holidays = holidayQuery
				.Where(x =>
					x.WorkCalendarPolicyId == attendancePolicy.WorkCalendarPolicyId &&
					x.FromDate <= date &&
					x.ToDate >= date)
				.ToList();
			var snapshots = holidays
				.Select(WorkCalendarHolidaySnapshotState.From)
				.ToList();

			foreach (var holiday in holidays)
			{
				holiday.Update(
					holiday.AcademicYearId,
					holiday.WorkCalendarPolicyId,
					holiday.FromDate,
					holiday.ToDate,
					holiday.HolidayName,
					holiday.Source,
					holiday.CalendarHolidayId,
					isIncluded,
					holiday.Notes);
				await holidayRepository.UpdateAsync(holiday, autoSave: false);
			}

			await uow.CompleteAsync();
			return snapshots;
		}
	}

	private async Task RestoreWorkCalendarHolidaySnapshotsAsync(List<WorkCalendarHolidaySnapshotState> snapshots)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var holidayRepository = scope.ServiceProvider.GetRequiredService<IRepository<WorkCalendarHoliday, Guid>>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			foreach (var snapshot in snapshots)
			{
				var holiday = await holidayRepository.GetAsync(snapshot.Id);
				holiday.Update(
					snapshot.AcademicYearId,
					snapshot.WorkCalendarPolicyId,
					snapshot.FromDate,
					snapshot.ToDate,
					snapshot.HolidayName,
					snapshot.Source,
					snapshot.CalendarHolidayId,
					snapshot.IsIncluded,
					snapshot.Notes);
				await holidayRepository.UpdateAsync(holiday, autoSave: false);
			}

			await uow.CompleteAsync();
		}
	}

	private sealed record WorkCalendarHolidaySnapshotState(
		Guid Id,
		Guid AcademicYearId,
		Guid WorkCalendarPolicyId,
		DateOnly FromDate,
		DateOnly ToDate,
		string HolidayName,
		WorkCalendarHolidaySource Source,
		Guid? CalendarHolidayId,
		bool IsIncluded,
		string? Notes)
	{
		public static WorkCalendarHolidaySnapshotState From(WorkCalendarHoliday holiday) =>
			new(
				holiday.Id,
				holiday.AcademicYearId,
				holiday.WorkCalendarPolicyId,
				holiday.FromDate,
				holiday.ToDate,
				holiday.HolidayName,
				holiday.Source,
				holiday.CalendarHolidayId,
				holiday.IsIncluded,
				holiday.Notes);
	}
}
