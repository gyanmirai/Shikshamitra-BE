using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ClosedXML.Excel;
using ShikshaMitra.Common;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Users;
using ShikshaMitra.HR.AttendanceAndLeaves.Import;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationMediums;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendanceImportAppService_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>, IAsyncLifetime
{
	private static readonly Guid TestTenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
	private readonly IAttendanceImportAppService _attendanceImportAppService;
	private readonly IRepository<Employee, Guid> _employeeRepository;
	private readonly IRepository<EmployeeOrganizationAssignment, Guid> _employeeOrganizationAssignmentRepository;
	private readonly IEmployeeAttendanceRepository _employeeAttendanceRepository;
	private readonly IIdentityRoleRepository _roleRepository;
	private readonly IRepository<EmployeeWorkShift, Guid> _shiftRepository;
	private readonly IRepository<AcademicYear, Guid> _academicYearRepository;
	private readonly IRepository<WorkCalendarPolicy, Guid> _workCalendarPolicyRepository;
	private readonly IRepository<PayrollPolicy, Guid> _payrollPolicyRepository;
	private readonly IRepository<AttendancePolicy, Guid> _attendancePolicyRepository;
	private readonly ILeavePolicyRepository _leavePolicyRepository;
	private readonly IRepository<LeavePolicyRule, Guid> _leavePolicyRuleRepository;
	private readonly IEducationBoardRepository _educationBoardRepository;
	private readonly IEducationMediumRepository _educationMediumRepository;
	private readonly IEducationMediumStageRepository _educationMediumStageRepository;
	private readonly EducationBoardManager _educationBoardManager;
	private readonly EducationMediumManager _educationMediumManager;
	private readonly EducationMediumStageManager _educationMediumStageManager;
	private readonly IGuidGenerator _guidGenerator;
	private readonly ICurrentTenant _currentTenant;
	private readonly IDisposable _tenantScope;

	public AttendanceImportAppService_Tests()
	{
		_attendanceImportAppService = GetRequiredService<IAttendanceImportAppService>();
		_employeeRepository = GetRequiredService<IRepository<Employee, Guid>>();
		_employeeOrganizationAssignmentRepository = GetRequiredService<IRepository<EmployeeOrganizationAssignment, Guid>>();
		_employeeAttendanceRepository = GetRequiredService<IEmployeeAttendanceRepository>();
		_roleRepository = GetRequiredService<IIdentityRoleRepository>();
		_shiftRepository = GetRequiredService<IRepository<EmployeeWorkShift, Guid>>();
		_academicYearRepository = GetRequiredService<IRepository<AcademicYear, Guid>>();
		_workCalendarPolicyRepository = GetRequiredService<IRepository<WorkCalendarPolicy, Guid>>();
		_payrollPolicyRepository = GetRequiredService<IRepository<PayrollPolicy, Guid>>();
		_attendancePolicyRepository = GetRequiredService<IRepository<AttendancePolicy, Guid>>();
		_leavePolicyRepository = GetRequiredService<ILeavePolicyRepository>();
		_leavePolicyRuleRepository = GetRequiredService<IRepository<LeavePolicyRule, Guid>>();
		_educationBoardRepository = GetRequiredService<IEducationBoardRepository>();
		_educationMediumRepository = GetRequiredService<IEducationMediumRepository>();
		_educationMediumStageRepository = GetRequiredService<IEducationMediumStageRepository>();
		_educationBoardManager = GetRequiredService<EducationBoardManager>();
		_educationMediumManager = GetRequiredService<EducationMediumManager>();
		_educationMediumStageManager = GetRequiredService<EducationMediumStageManager>();
		_guidGenerator = GetRequiredService<IGuidGenerator>();
		_currentTenant = GetRequiredService<ICurrentTenant>();
		_tenantScope = _currentTenant.Change(TestTenantId);
	}

	public override void Dispose()
	{
		_tenantScope.Dispose();
		base.Dispose();
	}

	public Task InitializeAsync() => WithUnitOfWorkAsync(async () =>
	{
		using var host = _currentTenant.Change(null);
		var tenants = GetRequiredService<ITenantRepository>();
		if (await tenants.FindAsync(TestTenantId) is not null)
			return;
		var school = await GetRequiredService<ITenantManager>().CreateAsync("Attendance Import Test School");
		typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(school, TestTenantId);
		await tenants.InsertAsync(school, autoSave: true);
	});

	public Task DisposeAsync() => Task.CompletedTask;

	[Fact]
	public async Task Should_Preview_And_Confirm_Csv_Import()
	{
		var employee = await CreateEmployeeAsync("csv");
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		var attendanceDateText = attendanceDate.ToString("dd-MM-yyyy");
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDateText},{employee.EmployeeCode},09:00 AM,05:30 PM,,Regular shift,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("attendance.csv", "text/csv", csv);

		preview.CanConfirm.ShouldBeTrue();
		preview.PreviewToken.ShouldNotBeNullOrWhiteSpace();
		preview.PayrollMonth.ShouldBe(attendanceDate.ToString("yyyy-MM"));
		preview.Summary.TotalRows.ShouldBe(1);
		preview.Summary.CreateCount.ShouldBe(1);
		preview.Rows.Count.ShouldBe(1);
		preview.Rows[0].Action.ShouldBe("create");
		preview.Rows[0].Errors.ShouldBeEmpty();

		await WithUnitOfWorkAsync(async () =>
		{
			var query = await _employeeAttendanceRepository.GetQueryableAsync();
			query.Any(x => x.EmployeeId == employee.Id && x.AttendanceDate == attendanceDate).ShouldBeFalse();
		});

		var confirm = await _attendanceImportAppService.ConfirmAsync(new AttendanceImportConfirmRequestDto
		{
			PreviewToken = preview.PreviewToken!
		});

		confirm.ProcessedRows.ShouldBe(1);
		confirm.CreatedCount.ShouldBe(1);
		confirm.ReplacedCount.ShouldBe(0);

		await WithUnitOfWorkAsync(async () =>
		{
			var query = await _employeeAttendanceRepository.GetQueryableAsync();
			var attendance = query.Single(x => x.EmployeeId == employee.Id && x.AttendanceDate == attendanceDate);
			attendance.StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);
			attendance.TimeIn.ShouldNotBeNull();
			attendance.TimeOut.ShouldNotBeNull();
		});
	}

	[Theory]
	[InlineData(-1, false)]
	[InlineData(0, true)]
	public async Task Workbook_date_time_cells_must_match_the_attendance_day(int dayOffset, bool valid)
	{
		var employee = await CreateEmployeeAsync("dated-cell");
		var date = await GetCoveredAttendanceDateAsync();
		var xlsx = BuildXlsxFile((date.ToString("dd-MM-yyyy"), employee.EmployeeCode, "", "", "", "",
			employee.FullName, employee.MobileNo));
		using var workbook = new XLWorkbook(new System.IO.MemoryStream(xlsx));
		var sheet = workbook.Worksheet(1);
		sheet.Cell(2, 3).Value = date.AddDays(dayOffset).ToDateTime(new TimeOnly(9, 0));
		sheet.Cell(2, 4).Value = date.ToDateTime(new TimeOnly(17, 0));
		using var stream = new System.IO.MemoryStream();
		workbook.SaveAs(stream);

		var preview = await _attendanceImportAppService.PreviewAsync("attendance.xlsx",
			"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", stream.ToArray());
		preview.CanConfirm.ShouldBe(valid);
		if (!valid)
			preview.Rows.Single().Errors.ShouldContain(error => error.Contains("Time In", StringComparison.Ordinal));
	}

	[Fact]
	public async Task Should_Preview_Xlsx_Import()
	{
		var employee = await CreateEmployeeAsync("xlsx");
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		var xlsx = BuildXlsxFile((
			attendanceDate.ToString("dd-MM-yyyy"),
			employee.EmployeeCode,
			string.Empty,
			string.Empty,
			"FullDayLeave",
			"Approved leave",
			employee.FullName,
			employee.MobileNo));

		var preview = await _attendanceImportAppService.PreviewAsync("attendance.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", xlsx);

		preview.CanConfirm.ShouldBeTrue();
		preview.Summary.ValidRows.ShouldBe(1);
		preview.Rows.Single().Action.ShouldBe("create");
		preview.Rows.Single().Status.ShouldBe("FullDayLeave");
	}

	[Fact]
	public async Task Should_Reject_Legacy_Excel_Before_Parsing()
	{
		await CreateEmployeeAsync("xls");
		var error = await Should.ThrowAsync<BusinessException>(() =>
			_attendanceImportAppService.PreviewAsync("staff.xls", "application/vnd.ms-excel", [1]));

		error.Code.ShouldBe(HRErrorCodes.AttendanceImportInvalidExtension);
	}

	[Fact]
	public async Task Should_Replace_Existing_Attendance_On_Confirm()
	{
		var employee = await CreateEmployeeAsync("replace");
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		var attendanceDateText = attendanceDate.ToString("dd-MM-yyyy");
		await WithUnitOfWorkAsync(async () =>
		{
			await _employeeAttendanceRepository.InsertAsync(new EmployeeAttendance
			{
				TenantId = _currentTenant.Id,
				EmployeeId = employee.Id,
				AttendanceDate = attendanceDate,
				StatusType = EmployeeAttendanceStatusType.Present,
				TimeIn = new DateTimeOffset(attendanceDate.Year, attendanceDate.Month, attendanceDate.Day, 9, 0, 0, TimeSpan.Zero),
				TimeOut = new DateTimeOffset(attendanceDate.Year, attendanceDate.Month, attendanceDate.Day, 17, 0, 0, TimeSpan.Zero)
			}, autoSave: true);
		});

		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDateText},{employee.EmployeeCode},,,HalfDayLeave,Updated by import,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("replace.csv", "text/csv", csv);
		preview.Rows.Single().Action.ShouldBe("replace");

		var confirm = await _attendanceImportAppService.ConfirmAsync(new AttendanceImportConfirmRequestDto
		{
			PreviewToken = preview.PreviewToken!
		});

		confirm.CreatedCount.ShouldBe(0);
		confirm.ReplacedCount.ShouldBe(1);

		await WithUnitOfWorkAsync(async () =>
		{
			var query = await _employeeAttendanceRepository.GetQueryableAsync();
			var attendance = query.Single(x => x.EmployeeId == employee.Id && x.AttendanceDate == attendanceDate);
			attendance.StatusType.ShouldBe(EmployeeAttendanceStatusType.HalfDayLeave);
			attendance.TimeIn.ShouldBeNull();
			attendance.TimeOut.ShouldBeNull();
		});
	}

	[Fact]
	public async Task Should_Reject_Duplicate_Rows_In_Same_File()
	{
		var employee = await CreateEmployeeAsync("duplicate");
		var attendanceDateText = (await GetCoveredAttendanceDateAsync()).ToString("dd-MM-yyyy");
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDateText},{employee.EmployeeCode},09:00 AM,05:00 PM,,Morning,{employee.FullName},{employee.MobileNo}",
			$"{attendanceDateText},{employee.EmployeeCode},09:15 AM,05:15 PM,,Duplicate,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("duplicate.csv", "text/csv", csv);

		preview.CanConfirm.ShouldBeFalse();
		preview.PreviewToken.ShouldBeNull();
		preview.Summary.InvalidRows.ShouldBe(2);
		preview.Rows.All(x => x.Errors.Count > 0).ShouldBeTrue();
	}

	[Fact]
	public async Task Should_Reject_Duplicate_FileName_In_Same_Payroll_Month()
	{
		var employee = await CreateEmployeeAsync("duplicatefile");
		var attendanceDateText = (await GetCoveredAttendanceDateAsync()).ToString("dd-MM-yyyy");
		var fileName = $"duplicate-file-{Guid.NewGuid():N}.csv";
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDateText},{employee.EmployeeCode},09:00 AM,05:00 PM,,First upload,{employee.FullName},{employee.MobileNo}");

		var abandoned = await _attendanceImportAppService.PreviewAsync(fileName, "text/csv", csv);
		var confirmed = await _attendanceImportAppService.PreviewAsync(fileName, "text/csv", csv);
		await _attendanceImportAppService.ConfirmAsync(new AttendanceImportConfirmRequestDto
		{
			PreviewToken = confirmed.PreviewToken!
		});

		var duplicate = await Should.ThrowAsync<BusinessException>(() =>
			_attendanceImportAppService.PreviewAsync(
				$"  {fileName.ToUpperInvariant()}  ",
				"text/csv",
				csv));

		duplicate.Code.ShouldBe(HRErrorCodes.AttendanceImportDuplicateFileName);

		var competingConfirmation = await Should.ThrowAsync<BusinessException>(() =>
			_attendanceImportAppService.ConfirmAsync(new AttendanceImportConfirmRequestDto
			{
				PreviewToken = abandoned.PreviewToken!
			}));
		competingConfirmation.Code.ShouldBe(HRErrorCodes.AttendanceImportDuplicateFileName);
	}

	[Fact]
	public async Task Should_Allow_Same_FileName_In_Different_Payroll_Month()
	{
		var employee = await CreateEmployeeAsync("samefilemonth");
		var firstAttendanceDate = await GetCoveredAttendanceDateAsync();
		var secondAttendanceDate = await GetCoveredAttendanceDateAsync(monthOffset: 1);
		var fileName = $"same-file-different-month-{Guid.NewGuid():N}.csv";
		var aprilCsv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{firstAttendanceDate:dd-MM-yyyy},{employee.EmployeeCode},09:00 AM,05:00 PM,,May upload,{employee.FullName},{employee.MobileNo}");
		var mayCsv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{secondAttendanceDate:dd-MM-yyyy},{employee.EmployeeCode},09:00 AM,05:00 PM,,June upload,{employee.FullName},{employee.MobileNo}");

		var aprilPreview = await _attendanceImportAppService.PreviewAsync(fileName, "text/csv", aprilCsv);
		await _attendanceImportAppService.ConfirmAsync(new AttendanceImportConfirmRequestDto
		{
			PreviewToken = aprilPreview.PreviewToken!
		});
		var mayPreview = await _attendanceImportAppService.PreviewAsync(fileName, "text/csv", mayCsv);

		mayPreview.CanConfirm.ShouldBeTrue();
		mayPreview.Summary.ValidRows.ShouldBe(1);
		mayPreview.PayrollMonth.ShouldBe(secondAttendanceDate.ToString("yyyy-MM"));
	}

	[Fact]
	public async Task Should_Reject_Confirmation_If_An_Add_Would_Now_Replace_Attendance()
	{
		var employee = await CreateEmployeeAsync("staleimport");
		var date = await GetCoveredAttendanceDateAsync();
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{date:dd-MM-yyyy},{employee.EmployeeCode},,,Absent,Imported,{employee.FullName},{employee.MobileNo}");
		var preview = await _attendanceImportAppService.PreviewAsync("stale.csv", "text/csv", csv);
		preview.Rows.Single().Action.ShouldBe("create");
		await WithUnitOfWorkAsync(async () => await _employeeAttendanceRepository.InsertAsync(new EmployeeAttendance
		{
			TenantId = _currentTenant.Id,
			EmployeeId = employee.Id,
			AttendanceDate = date,
			StatusType = EmployeeAttendanceStatusType.FullDayLeave,
			Remarks = "Recorded after preview"
		}, autoSave: true));

		var error = await Should.ThrowAsync<BusinessException>(() =>
			_attendanceImportAppService.ConfirmAsync(new AttendanceImportConfirmRequestDto
			{
				PreviewToken = preview.PreviewToken!
			}));

		error.Code.ShouldBe(HRErrorCodes.AttendanceImportPreviewStale);
		await WithUnitOfWorkAsync(async () =>
		{
			var query = await _employeeAttendanceRepository.GetQueryableAsync();
			query.Single(x => x.EmployeeId == employee.Id && x.AttendanceDate == date)
				.Remarks.ShouldBe("Recorded after preview");
		});
	}

	[Fact]
	public async Task Should_Reject_Confirmation_If_Capture_Mode_Changes()
	{
		var employee = await CreateEmployeeAsync("modechanged");
		var date = await GetCoveredAttendanceDateAsync();
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{date:dd-MM-yyyy},{employee.EmployeeCode},08:00 AM,05:30 PM,,,,");
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30, penaltyType: AttendancePenaltyType.None, captureMode: AttendanceCaptureMode.Integrated);
		var preview = await _attendanceImportAppService.PreviewAsync("mode-change.csv", "text/csv", csv);
		preview.CanConfirm.ShouldBeTrue();
		preview.Rows.Single().TimeIn.ShouldNotBeNullOrWhiteSpace();

		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30, penaltyType: AttendancePenaltyType.None, captureMode: AttendanceCaptureMode.ManualStatus);
		var error = await Should.ThrowAsync<BusinessException>(() =>
			_attendanceImportAppService.ConfirmAsync(new AttendanceImportConfirmRequestDto
			{
				PreviewToken = preview.PreviewToken!
			}));
		error.Code.ShouldBe(HRErrorCodes.AttendanceImportPreviewStale);
	}

	[Fact]
	public async Task Should_Auto_Mark_Half_Day_When_Worked_Time_Is_Below_Full_Day_Threshold()
	{
		var shiftId = await EnsureFullDayShiftExistsAsync();
		var employee = await CreateEmployeeAsync("lowwork", shiftId);
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDate:dd-MM-yyyy},{employee.EmployeeCode},11:30 AM,05:30 PM,,Low worked time,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("low-worked-time.csv", "text/csv", csv);

		preview.CanConfirm.ShouldBeTrue();
		var row = preview.Rows.Single();
		row.Status.ShouldBe(EmployeeAttendanceStatusType.HalfDayLeave.ToString());
		row.Warnings.ShouldContain(x => x.Contains("Auto-marked Half Day", StringComparison.OrdinalIgnoreCase));

		await _attendanceImportAppService.ConfirmAsync(new AttendanceImportConfirmRequestDto
		{
			PreviewToken = preview.PreviewToken!
		});

		await WithUnitOfWorkAsync(async () =>
		{
			var query = await _employeeAttendanceRepository.GetQueryableAsync();
			var attendance = query.Single(x => x.EmployeeId == employee.Id && x.AttendanceDate == attendanceDate);
			attendance.StatusType.ShouldBe(EmployeeAttendanceStatusType.HalfDayLeave);
		});
	}

	[Fact]
	public async Task Should_Auto_Mark_Half_Day_When_Late_Arrival_Exceeds_Grace_Time()
	{
		var shiftId = await EnsureEightToFiveShiftExistsAsync();
		var employee = await CreateEmployeeAsync("latehalfday", shiftId);
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30,
			penaltyType: AttendancePenaltyType.DeductHalfDay);
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDate:dd-MM-yyyy},{employee.EmployeeCode},08:35 AM,05:30 PM,,Late beyond grace,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("late-half-day.csv", "text/csv", csv);

		preview.CanConfirm.ShouldBeTrue();
		var row = preview.Rows.Single();
		row.Status.ShouldBe(EmployeeAttendanceStatusType.HalfDayLeave.ToString());
		row.Warnings.ShouldContain(x => x.Contains("Auto-marked Half Day", StringComparison.OrdinalIgnoreCase));

		await _attendanceImportAppService.ConfirmAsync(new AttendanceImportConfirmRequestDto
		{
			PreviewToken = preview.PreviewToken!
		});

		await WithUnitOfWorkAsync(async () =>
		{
			var query = await _employeeAttendanceRepository.GetQueryableAsync();
			var attendance = query.Single(x => x.EmployeeId == employee.Id && x.AttendanceDate == attendanceDate);
			attendance.StatusType.ShouldBe(EmployeeAttendanceStatusType.HalfDayLeave);
		});
	}

	[Fact]
	public async Task Take_Attendance_Should_Auto_Mark_Half_Day_When_Late_Arrival_Exceeds_Grace_Time()
	{
		var shiftId = await EnsureEightToFiveShiftExistsAsync();
		var employee = await CreateEmployeeAsync("manualsave", shiftId);
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30,
			penaltyType: AttendancePenaltyType.DeductHalfDay);

		await SaveAttendanceAsync(attendanceDate, new TakeAttendanceSaveEntryDto
		{
			EmployeeId = employee.Id,
			StatusWire = "PRESENT",
			InTime = "08:35:00",
			OutTime = "17:30:00",
			Remarks = "Late beyond grace from mark attendance"
		});

		await WithUnitOfWorkAsync(async () =>
		{
			var query = await _employeeAttendanceRepository.GetQueryableAsync();
			var attendance = query.Single(x => x.EmployeeId == employee.Id && x.AttendanceDate == attendanceDate);
			attendance.StatusType.ShouldBe(EmployeeAttendanceStatusType.HalfDayLeave);
		});
	}

	[Fact]
	public async Task Take_Attendance_Should_Reject_Present_When_No_Punches_In_Time_Based_Mode()
	{
		var employee = await CreateEmployeeAsync("presentnopunch");
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30,
			penaltyType: AttendancePenaltyType.None);

		var exception = await Should.ThrowAsync<BusinessException>(() => SaveAttendanceAsync(attendanceDate, new TakeAttendanceSaveEntryDto
		{
			EmployeeId = employee.Id,
			StatusWire = "PRESENT",
			InTime = null,
			OutTime = null,
			Remarks = "Invalid present without punches"
		}));
		exception.Code.ShouldBe(HRErrorCodes.AttendancePolicyEvaluationInvalidPunches);
	}

	[Fact]
	public async Task Take_Attendance_Should_Save_Explicit_Absent_When_No_Punches_In_Time_Based_Mode()
	{
		var employee = await CreateEmployeeAsync("absentnopunch");
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30,
			penaltyType: AttendancePenaltyType.None);

		await SaveAttendanceAsync(attendanceDate, new TakeAttendanceSaveEntryDto
		{
			EmployeeId = employee.Id,
			StatusWire = "ABSENT",
			InTime = null,
			OutTime = null,
			Remarks = "Absent without punches"
		});

		await WithUnitOfWorkAsync(async () =>
		{
			var query = await _employeeAttendanceRepository.GetQueryableAsync();
			var attendance = query.Single(x => x.EmployeeId == employee.Id && x.AttendanceDate == attendanceDate);
			attendance.StatusType.ShouldBe(EmployeeAttendanceStatusType.FullDayLeave);
			attendance.TimeIn.ShouldBeNull();
			attendance.TimeOut.ShouldBeNull();
		});
	}

	[Fact]
	public async Task Integration_Writer_Should_Skip_Time_Based_Evaluation_In_Manual_Status_Mode()
	{
		var shiftId = await EnsureEightToFiveShiftExistsAsync();
		var employee = await CreateEmployeeAsync("integrationmanual", shiftId);
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30,
			penaltyType: AttendancePenaltyType.DeductHalfDay,
			captureMode: AttendanceCaptureMode.ManualStatus);

		await WithUnitOfWorkAsync(async () =>
		{
			var writer = GetRequiredService<AttendanceIntegrationRunAttendanceWriter>();
			var outcome = await writer.UpsertAttendanceAndBuildImportRowsAsync(
				[
					new ParsedIntegrationRow(
						new AttendanceIntegrationRunRowDto
						{
							EmployeeId = employee.Id,
							AttendanceDate = attendanceDate.ToString("dd-MM-yyyy"),
							TimeIn = new DateTimeOffset(attendanceDate.Year, attendanceDate.Month, attendanceDate.Day, 8, 35, 0, TimeSpan.Zero).ToString("o"),
							TimeOut = new DateTimeOffset(attendanceDate.Year, attendanceDate.Month, attendanceDate.Day, 17, 30, 0, TimeSpan.Zero).ToString("o"),
							Status = EmployeeAttendanceStatusType.Present,
							Remarks = "Manual mode integration row"
						},
						attendanceDate)
				],
				_guidGenerator.Create());

			outcome.Created.ShouldBe(1);
			outcome.ImportRows.Single().Status.ShouldBe(EmployeeAttendanceStatusType.Present.ToString());
			outcome.ImportRows.Single().Warnings.ShouldBeEmpty();
		});

		await WithUnitOfWorkAsync(async () =>
		{
			var query = await _employeeAttendanceRepository.GetQueryableAsync();
			var attendance = query.Single(x => x.EmployeeId == employee.Id && x.AttendanceDate == attendanceDate);
			attendance.StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);
			attendance.TimeIn.ShouldBeNull();
			attendance.TimeOut.ShouldBeNull();
		});
	}

	[Fact]
	public async Task Integration_Writer_Should_Clear_Previous_Punches_When_Replacement_Row_Has_No_Times()
	{
		var shiftId = await EnsureEightToFiveShiftExistsAsync();
		var employee = await CreateEmployeeAsync("integrationclearpunch", shiftId);
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30,
			penaltyType: AttendancePenaltyType.None,
			captureMode: AttendanceCaptureMode.ManualStatus);
		await InsertAttendanceAsync(
			employee.Id,
			attendanceDate,
			EmployeeAttendanceStatusType.Present,
			new TimeOnly(8, 0),
			new TimeOnly(17, 30));

		await WithUnitOfWorkAsync(async () =>
		{
			var writer = GetRequiredService<AttendanceIntegrationRunAttendanceWriter>();
			var outcome = await writer.UpsertAttendanceAndBuildImportRowsAsync(
				[
					new ParsedIntegrationRow(
						new AttendanceIntegrationRunRowDto
						{
							EmployeeId = employee.Id,
							AttendanceDate = attendanceDate.ToString("dd-MM-yyyy"),
							TimeIn = null,
							TimeOut = null,
							Status = EmployeeAttendanceStatusType.FullDayLeave,
							Remarks = "Replacement row intentionally has no punches"
						},
						attendanceDate)
				],
				_guidGenerator.Create());

			outcome.Created.ShouldBe(0);
			outcome.Replaced.ShouldBe(1);
		});

		await WithUnitOfWorkAsync(async () =>
		{
			var query = await _employeeAttendanceRepository.GetQueryableAsync();
			var attendance = query.Single(x => x.EmployeeId == employee.Id && x.AttendanceDate == attendanceDate);
			attendance.StatusType.ShouldBe(EmployeeAttendanceStatusType.FullDayLeave);
			attendance.TimeIn.ShouldBeNull();
			attendance.TimeOut.ShouldBeNull();
		});
	}

	[Fact]
	public async Task Should_Keep_Present_When_Late_Arrival_Equals_Grace_Time()
	{
		var shiftId = await EnsureEightToFiveShiftExistsAsync();
		var employee = await CreateEmployeeAsync("lateboundary", shiftId);
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30,
			penaltyType: AttendancePenaltyType.DeductHalfDay);
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDate:dd-MM-yyyy},{employee.EmployeeCode},08:30 AM,05:30 PM,,Late at grace,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("late-boundary.csv", "text/csv", csv);

		preview.CanConfirm.ShouldBeTrue();
		var row = preview.Rows.Single();
		row.Status.ShouldBe(EmployeeAttendanceStatusType.Present.ToString());
		row.Warnings.ShouldNotContain(x => x.Contains("late arrival", StringComparison.OrdinalIgnoreCase));
	}

	[Fact]
	public async Task Should_Keep_Present_When_Late_Penalty_Is_None()
	{
		var shiftId = await EnsureEightToFiveShiftExistsAsync();
		var employee = await CreateEmployeeAsync("latenopenalty", shiftId);
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30,
			penaltyType: AttendancePenaltyType.None);
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDate:dd-MM-yyyy},{employee.EmployeeCode},08:35 AM,05:30 PM,,Late no penalty,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("late-no-penalty.csv", "text/csv", csv);

		preview.CanConfirm.ShouldBeTrue();
		var row = preview.Rows.Single();
		row.Status.ShouldBe(EmployeeAttendanceStatusType.Present.ToString());
	}

	[Theory]
	[InlineData(AttendancePenaltyType.Warning, "warning action")]
	[InlineData(AttendancePenaltyType.SalaryDeduction, "salary deduction marker")]
	public async Task Should_Keep_Present_And_Warn_When_Late_Penalty_Does_Not_Change_Status(
		AttendancePenaltyType penaltyType,
		string warningText)
	{
		var shiftId = await EnsureEightToFiveShiftExistsAsync();
		var employee = await CreateEmployeeAsync($"late{penaltyType}", shiftId);
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30,
			penaltyType: penaltyType);
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDate:dd-MM-yyyy},{employee.EmployeeCode},08:35 AM,05:30 PM,,Late non-status penalty,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("late-non-status-penalty.csv", "text/csv", csv);

		preview.CanConfirm.ShouldBeTrue();
		var row = preview.Rows.Single();
		row.Status.ShouldBe(EmployeeAttendanceStatusType.Present.ToString());
		row.Warnings.ShouldContain(x => x.Contains(warningText, StringComparison.OrdinalIgnoreCase));
	}

	[Fact]
	public async Task Should_Warn_But_Keep_Present_When_Late_Count_Is_Below_Trigger()
	{
		var shiftId = await EnsureEightToFiveShiftExistsAsync();
		var employee = await CreateEmployeeAsync("latebelowtrigger", shiftId);
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30,
			penaltyType: AttendancePenaltyType.DeductHalfDay,
			maxLateAllowedPerMonth: 1);
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDate:dd-MM-yyyy},{employee.EmployeeCode},08:35 AM,05:30 PM,,First late below trigger,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("late-below-trigger.csv", "text/csv", csv);

		preview.CanConfirm.ShouldBeTrue();
		var row = preview.Rows.Single();
		row.Status.ShouldBe(EmployeeAttendanceStatusType.Present.ToString());
		row.Warnings.ShouldContain(x => x.Contains("late arrival", StringComparison.OrdinalIgnoreCase));
		row.Warnings.ShouldNotContain(x => x.Contains("Auto-marked Half Day", StringComparison.OrdinalIgnoreCase));
	}

	[Fact]
	public async Task Should_Apply_Late_Penalty_When_Monthly_Late_Count_Reaches_Trigger()
	{
		var shiftId = await EnsureEightToFiveShiftExistsAsync();
		var employee = await CreateEmployeeAsync("latetrigger", shiftId);
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30,
			penaltyType: AttendancePenaltyType.DeductHalfDay,
			maxLateAllowedPerMonth: 1);
		await InsertAttendanceAsync(
			employee.Id,
			attendanceDate.AddDays(-1),
			EmployeeAttendanceStatusType.Present,
			new TimeOnly(8, 35),
			new TimeOnly(17, 30));
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDate:dd-MM-yyyy},{employee.EmployeeCode},08:35 AM,05:30 PM,,Second late triggers,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("late-trigger.csv", "text/csv", csv);

		preview.CanConfirm.ShouldBeTrue();
		var row = preview.Rows.Single();
		row.Status.ShouldBe(EmployeeAttendanceStatusType.HalfDayLeave.ToString());
		row.Warnings.ShouldContain(x => x.Contains("Auto-marked Half Day", StringComparison.OrdinalIgnoreCase));
	}

	[Theory]
	[InlineData(-300)]
	[InlineData(330)]
	public async Task Prior_Ordinary_Late_Evidence_Uses_The_Same_Stored_Clock_Regardless_Of_Offset(int offsetMinutes)
	{
		var shiftId = await EnsureEightToFiveShiftExistsAsync();
		var employee = await CreateEmployeeAsync("priorlateoffset", shiftId);
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		var priorDate = attendanceDate.AddDays(-1);
		var priorArrival = new DateTimeOffset(priorDate.ToDateTime(new TimeOnly(8, 35)), TimeSpan.Zero)
			.ToOffset(TimeSpan.FromMinutes(offsetMinutes));

		await WithUnitOfWorkAsync(async () =>
		{
			var evaluator = GetRequiredService<AttendancePolicyLateArrivalEvaluator>();
			var prior = await evaluator.ReadPriorEvidenceAsync(employee.Id, attendanceDate,
				[new AttendancePolicyEvaluationPunchContext(priorDate, priorArrival)]);
			var evidence = prior.Single();
			evidence.Date.ShouldBe(priorDate);
			evidence.Clock.ShouldBe(new TimeOnly(8, 35));
			evidence.Expected.ShouldBe(new TimeOnly(8, 0));
		});
	}

	[Fact]
	public async Task Should_Apply_Late_Penalty_To_Second_Late_In_Same_Import_Batch()
	{
		var shiftId = await EnsureEightToFiveShiftExistsAsync();
		var employee = await CreateEmployeeAsync("latebatch", shiftId);
		var firstAttendanceDate = await GetCoveredAttendanceDateAsync();
		var secondAttendanceDate = firstAttendanceDate.AddDays(1);
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30,
			penaltyType: AttendancePenaltyType.DeductHalfDay,
			maxLateAllowedPerMonth: 1);
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{firstAttendanceDate:dd-MM-yyyy},{employee.EmployeeCode},08:35 AM,05:30 PM,,First batch late,{employee.FullName},{employee.MobileNo}",
			$"{secondAttendanceDate:dd-MM-yyyy},{employee.EmployeeCode},08:35 AM,05:30 PM,,Second batch late,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("late-batch-trigger.csv", "text/csv", csv);

		preview.CanConfirm.ShouldBeTrue();
		var firstRow = preview.Rows.Single(x => x.AttendanceDate == firstAttendanceDate.ToString("dd-MM-yyyy"));
		var secondRow = preview.Rows.Single(x => x.AttendanceDate == secondAttendanceDate.ToString("dd-MM-yyyy"));
		firstRow.Status.ShouldBe(EmployeeAttendanceStatusType.Present.ToString());
		firstRow.Warnings.ShouldContain(x => x.Contains("late arrival", StringComparison.OrdinalIgnoreCase));
		firstRow.Warnings.ShouldNotContain(x => x.Contains("Auto-marked Half Day", StringComparison.OrdinalIgnoreCase));
		secondRow.Status.ShouldBe(EmployeeAttendanceStatusType.HalfDayLeave.ToString());
		secondRow.Warnings.ShouldContain(x => x.Contains("Auto-marked Half Day", StringComparison.OrdinalIgnoreCase));

		await _attendanceImportAppService.ConfirmAsync(new AttendanceImportConfirmRequestDto
		{
			PreviewToken = preview.PreviewToken!
		});

		await WithUnitOfWorkAsync(async () =>
		{
			var query = await _employeeAttendanceRepository.GetQueryableAsync();
			var attendance = query
				.Where(x => x.EmployeeId == employee.Id && (x.AttendanceDate == firstAttendanceDate || x.AttendanceDate == secondAttendanceDate))
				.ToDictionary(x => x.AttendanceDate);
			attendance[firstAttendanceDate].StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);
			attendance[secondAttendanceDate].StatusType.ShouldBe(EmployeeAttendanceStatusType.HalfDayLeave);
		});
	}

	[Theory]
	[InlineData("12:44 PM", EmployeeAttendanceStatusType.FullDayLeave, "Auto-marked Absent", "below half-day threshold 50%")]
	[InlineData("12:45 PM", EmployeeAttendanceStatusType.HalfDayLeave, "Auto-marked Half Day", "below full-day threshold 75%")]
	public async Task Half_day_threshold_decides_absence_when_the_absent_threshold_is_zero(
		string timeOut, EmployeeAttendanceStatusType expected, string label, string reason)
	{
		var shiftId = await EnsureEightToFiveShiftExistsAsync();
		var employee = await CreateEmployeeAsync($"half{(int)expected}", shiftId);
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		await SetDefaultAttendancePolicyRulesAsync(graceTime: 30, penaltyType: AttendancePenaltyType.None);
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDate:dd-MM-yyyy},{employee.EmployeeCode},08:00 AM,{timeOut},,Around half the shift,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("half-day-threshold.csv", "text/csv", csv);

		var row = preview.Rows.Single();
		row.Status.ShouldBe(expected.ToString());
		row.Warnings.ShouldContain(x => x.Contains(label) && x.Contains(reason));
	}

	[Fact]
	public async Task Should_Not_Upgrade_Lower_Worked_Time_Status_When_Late_Penalty_Is_Less_Severe()
	{
		var shiftId = await EnsureEightToFiveShiftExistsAsync();
		var employee = await CreateEmployeeAsync("latenoupgrade", shiftId);
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30,
			penaltyType: AttendancePenaltyType.DeductHalfDay,
			absentThresholdPercentage: 50);
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDate:dd-MM-yyyy},{employee.EmployeeCode},08:35 AM,08:45 AM,,Late but absent by worked time,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("late-no-upgrade.csv", "text/csv", csv);

		preview.CanConfirm.ShouldBeTrue();
		var row = preview.Rows.Single();
		row.Status.ShouldBe(EmployeeAttendanceStatusType.FullDayLeave.ToString());
		row.Warnings.ShouldContain(x => x.Contains("Auto-marked Absent", StringComparison.OrdinalIgnoreCase));
		row.Warnings.ShouldContain(x => x.Contains("late arrival", StringComparison.OrdinalIgnoreCase));
		row.Warnings.ShouldNotContain(x => x.Contains("Auto-marked Half Day", StringComparison.OrdinalIgnoreCase));
	}

	[Fact]
	public async Task Should_Mark_Half_Day_When_One_Punch_And_Missing_Punch_Policy_Is_Half_Day()
	{
		var employee = await CreateEmployeeAsync("missinghalf");
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30,
			penaltyType: AttendancePenaltyType.None,
			missingPunchBehavior: AttendanceMissingPunchBehavior.MarkHalfDay);
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDate:dd-MM-yyyy},{employee.EmployeeCode},08:00 AM,,,One punch half day,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("missing-half-day.csv", "text/csv", csv);

		preview.CanConfirm.ShouldBeTrue();
		var row = preview.Rows.Single();
		row.Status.ShouldBe(EmployeeAttendanceStatusType.HalfDayLeave.ToString());
		row.Warnings.ShouldContain(x => x.Contains("missing punch", StringComparison.OrdinalIgnoreCase));
	}

	[Fact]
	public async Task Should_Mark_Absent_When_One_Punch_And_Missing_Punch_Policy_Is_Absent()
	{
		var employee = await CreateEmployeeAsync("missingabsent");
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30,
			penaltyType: AttendancePenaltyType.None,
			missingPunchBehavior: AttendanceMissingPunchBehavior.MarkAbsent);
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDate:dd-MM-yyyy},{employee.EmployeeCode},08:00 AM,,,One punch absent,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("missing-absent.csv", "text/csv", csv);

		preview.CanConfirm.ShouldBeTrue();
		var row = preview.Rows.Single();
		row.Status.ShouldBe(EmployeeAttendanceStatusType.FullDayLeave.ToString());
		row.Warnings.ShouldContain(x => x.Contains("missing punch", StringComparison.OrdinalIgnoreCase));
	}

	[Fact]
	public async Task Should_Return_Row_Error_When_One_Punch_And_Missing_Punch_Policy_Requires_Review()
	{
		var employee = await CreateEmployeeAsync("missingreview");
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30,
			penaltyType: AttendancePenaltyType.None,
			missingPunchBehavior: AttendanceMissingPunchBehavior.RequiresReview);
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDate:dd-MM-yyyy},{employee.EmployeeCode},08:00 AM,,,One punch review,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("missing-review.csv", "text/csv", csv);

		preview.CanConfirm.ShouldBeFalse();
		preview.Rows.Single().Errors.ShouldContain(x => x.Contains("Time In and Time Out", StringComparison.OrdinalIgnoreCase));
	}

	[Fact]
	public async Task Should_Not_Warn_When_Early_Exit_Is_Within_Grace()
	{
		var shiftId = await EnsureEightToFiveShiftExistsAsync();
		var employee = await CreateEmployeeAsync("earlywithin", shiftId);
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30,
			penaltyType: AttendancePenaltyType.None,
			earlyExitEnabled: true,
			earlyExitGraceTime: 15);
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDate:dd-MM-yyyy},{employee.EmployeeCode},08:00 AM,05:20 PM,,Within early grace,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("early-within-grace.csv", "text/csv", csv);

		preview.CanConfirm.ShouldBeTrue();
		var row = preview.Rows.Single();
		row.Status.ShouldBe(EmployeeAttendanceStatusType.Present.ToString());
		row.Warnings.ShouldNotContain(x => x.Contains("early exit", StringComparison.OrdinalIgnoreCase));
	}

	[Fact]
	public async Task Should_Warn_When_Early_Exit_Exceeds_Grace_Without_Downgrading_Status()
	{
		var shiftId = await EnsureEightToFiveShiftExistsAsync();
		var employee = await CreateEmployeeAsync("earlybeyond", shiftId);
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30,
			penaltyType: AttendancePenaltyType.None,
			earlyExitEnabled: true,
			earlyExitGraceTime: 15);
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDate:dd-MM-yyyy},{employee.EmployeeCode},08:00 AM,05:00 PM,,Beyond early grace,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("early-beyond-grace.csv", "text/csv", csv);

		preview.CanConfirm.ShouldBeTrue();
		var row = preview.Rows.Single();
		row.Status.ShouldBe(EmployeeAttendanceStatusType.Present.ToString());
		row.Warnings.ShouldContain(x => x.Contains("early exit", StringComparison.OrdinalIgnoreCase));
	}

	[Fact]
	public async Task Should_Not_Apply_Late_Arrival_Penalty_To_Early_Exit_Warnings()
	{
		var shiftId = await EnsureEightToFiveShiftExistsAsync();
		var employee = await CreateEmployeeAsync("earlypenalty", shiftId);
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		await SetDefaultAttendancePolicyRulesAsync(
			graceTime: 30,
			maxLateAllowedPerMonth: 0,
			penaltyType: AttendancePenaltyType.DeductFullDay,
			penaltyCountThreshold: 1,
			earlyExitEnabled: true,
			earlyExitGraceTime: 15);
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDate:dd-MM-yyyy},{employee.EmployeeCode},08:00 AM,05:00 PM,,Early exit only,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("early-exit-penalty.csv", "text/csv", csv);

		preview.CanConfirm.ShouldBeTrue();
		var row = preview.Rows.Single();
		row.Status.ShouldBe(EmployeeAttendanceStatusType.Present.ToString());
		row.Warnings.ShouldContain(x => x.Contains("early exit", StringComparison.OrdinalIgnoreCase));
		row.Warnings.ShouldNotContain(x => x.Contains("Auto-marked", StringComparison.OrdinalIgnoreCase));
	}

	[Fact]
	public async Task Should_Return_Row_Error_When_Employee_Has_No_Shift_For_Worked_Time_Evaluation()
	{
		var employee = await CreateEmployeeAsync("noshift", assignShift: false);
		var attendanceDate = await GetCoveredAttendanceDateAsync();
		var csv = BuildCsv(
			"Attendance Date,Employee Code,Time In,Time Out,Status,Remarks,Employee Name,Contact No",
			$"{attendanceDate:dd-MM-yyyy},{employee.EmployeeCode},09:00 AM,05:00 PM,,Missing shift,{employee.FullName},{employee.MobileNo}");

		var preview = await _attendanceImportAppService.PreviewAsync("missing-shift.csv", "text/csv", csv);

		preview.CanConfirm.ShouldBeFalse();
		preview.Summary.InvalidRows.ShouldBe(1);
		preview.Rows.Single().Errors.ShouldContain("No employee work shift is assigned for this date.");
	}

	private Task<TakeAttendanceSaveOutput> SaveAttendanceAsync(DateOnly date, TakeAttendanceSaveEntryDto entry) =>
		GetRequiredService<ITakeAttendanceAppService>().SaveDayAsync(new TakeAttendanceSaveInput
		{
			AttendanceDate = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
			Entries = [entry]
		});

	private Task<(Guid Id, string EmployeeCode, string FullName, string MobileNo)> CreateEmployeeAsync(
		string suffix, Guid? shiftIdOverride = null, bool assignShift = true) =>
		WithUnitOfWorkAsync(async () =>
		{
			await EnsureImportOperatorAsync();
			var roleId = await EnsureRoleExistsAsync();
			var shiftId = assignShift ? shiftIdOverride ?? await EnsureShiftExistsAsync() : (Guid?)null;
			var academicYear = await EnsurePolicyBaselineAsync();
			var organizationId = await EnsurePolicyBaselineStageAsync(academicYear.Id);
			var unique = Guid.NewGuid().ToString("N")[..6];
			var joiningDate = new DateOnly(2024, 1, 1);
			var mobileNo = BuildPhoneNumber();
			var employee = new Employee(_guidGenerator.Create(), _currentTenant.Id, userId: null,
				employeeCode: $"ATT{unique}", basicInfo: new EmployeeBasicInfo(
					ProfilePictureBlobName: null, LastName: "Import", FirstName: $"Emp{suffix}{unique}", MiddleName: null, ShortName: null,
					EmployeeStatusType: EmployeeStatusType.Active, DateOfBirth: new DateOnly(1990, 5, 15), FamilyCast: "General",
					CastType: CastType.General, GenderType: GenderType.Male, Religion: null, MaritalStatus: null, BloodGroup: null,
					MobileNo: mobileNo, SecondaryMobileNo: null, Email: BuildEmail(suffix), PanNo: UniquePan(), AdharNo: UniqueAdhar(),
					Address1: null, Address2: null, Address3: null, Department: null, Designation: null, DateOfJoining: joiningDate,
					EmployeeGroup: EmployeeGroupType.NonTeaching, Qualification: null, RoleId: roleId, IdentificationMark1: null,
					City: null, State: null, Country: null, PinCode: null, ShiftId: shiftId),
				bankDetails: null, workExperiences: null);
			await _employeeRepository.InsertAsync(employee, autoSave: true);
			await _employeeOrganizationAssignmentRepository.InsertAsync(
				new EmployeeOrganizationAssignment(_guidGenerator.Create(), _currentTenant.Id, employee.Id, organizationId),
				autoSave: true);
			if (shiftId.HasValue)
			{
				var shift = await _shiftRepository.GetAsync(shiftId.Value);
				await GetRequiredService<IRepository<EmployeeShiftAssignment, Guid>>().InsertAsync(
					new EmployeeShiftAssignment(_guidGenerator.Create(), employee.Id, shift, joiningDate), autoSave: true);
			}
			return (employee.Id, employee.EmployeeCode, employee.EmployeeNameWithFather, mobileNo);
		});

	private async Task EnsureImportOperatorAsync()
	{
		var userId = GetRequiredService<ICurrentUser>().GetId();
		var users = GetRequiredService<IRepository<IdentityUser, Guid>>();
		if (await users.FindAsync(userId) == null)
		{
			await users.InsertAsync(new IdentityUser(userId, "attendance-import-operator",
				"attendance-import-operator@example.invalid", _currentTenant.Id), autoSave: true);
		}

		var scopes = GetRequiredService<IRepository<UserScopeAssignment, Guid>>();
		if (!await scopes.AnyAsync(x => x.UserId == userId))
		{
			await scopes.InsertAsync(new UserScopeAssignment(_guidGenerator.Create(), _currentTenant.Id,
				userId: userId, description: "Attendance import fixture school-wide scope"), autoSave: true);
		}
	}

	private async Task<Guid> EnsurePolicyBaselineStageAsync(Guid academicYearId)
	{
		var boards = await _educationBoardRepository.GetListAsync(x => x.AcademicYearId == academicYearId);
		foreach (var existingBoard in boards)
		{
			var existingMedium = (await _educationMediumRepository.GetListAsync(x => x.EducationBoardId == existingBoard.Id))
				.FirstOrDefault();
			if (existingMedium == null)
			{
				continue;
			}

			var existingStage = (await _educationMediumStageRepository.GetListAsync(x => x.EducationMediumId == existingMedium.Id))
				.FirstOrDefault();
			if (existingStage != null)
			{
				return existingStage.Id;
			}
		}

		var board = boards.FirstOrDefault();
		if (board == null)
		{
			board = await _educationBoardManager.CreateAsync(academicYearId, EducationBoardType.CBSE);
			await _educationBoardRepository.InsertAsync(board, autoSave: true);
		}

		var medium = (await _educationMediumRepository.GetListAsync(x => x.EducationBoardId == board.Id))
			.FirstOrDefault();
		if (medium == null)
		{
			medium = await _educationMediumManager.CreateAsync(board.Id, $"ImportMedium-{Guid.NewGuid():N}"[..24]);
			await _educationMediumRepository.InsertAsync(medium, autoSave: true);
		}

		var stage = await _educationMediumStageManager.CreateAsync(medium.Id, $"ImportStage-{Guid.NewGuid():N}"[..23]);
		await _educationMediumStageRepository.InsertAsync(stage, autoSave: true);
		return stage.Id;
	}

	private async Task<Guid> EnsureRoleExistsAsync()
	{
		return await Employees.EmployeeRoleTestHelper.EnsureAssignableRoleAsync(
			_roleRepository,
			_guidGenerator,
			_currentTenant.Id,
			"AttendanceImportRole");
	}

	private Task<Guid> EnsureShiftExistsAsync() =>
		EnsureShiftExistsAsync("Attendance Import Test Shift", new TimeOnly(8, 0), new TimeOnly(16, 0));

	private Task<Guid> EnsureFullDayShiftExistsAsync() =>
		EnsureShiftExistsAsync("Attendance Import Full Day Test Shift", new TimeOnly(7, 0), new TimeOnly(17, 30));

	private Task<Guid> EnsureEightToFiveShiftExistsAsync() =>
		EnsureShiftExistsAsync("Attendance Import Eight To Five Test Shift", new TimeOnly(8, 0), new TimeOnly(17, 30));

	private Task<Guid> EnsureShiftExistsAsync(string name, TimeOnly start, TimeOnly end) =>
		WithUnitOfWorkAsync(async () =>
		{
			var existing = await _shiftRepository.FindAsync(x => x.ShiftName == name);
			if (existing != null)
			{
				return existing.Id;
			}

			var shift = new EmployeeWorkShift(_guidGenerator.Create(), _currentTenant.Id, name, start, end);
			await _shiftRepository.InsertAsync(shift, autoSave: true);
			return shift.Id;
		});

	private async Task<DateOnly> GetCoveredAttendanceDateAsync(int monthOffset = 0)
	{
		var academicYear = await WithUnitOfWorkAsync(EnsurePolicyBaselineAsync);
		return DateOnly.FromDateTime(academicYear.StartDate.AddMonths(monthOffset).AddDays(14));
	}

	private async Task SetDefaultAttendancePolicyRulesAsync(
		int graceTime,
		AttendancePenaltyType penaltyType,
		int? maxLateAllowedPerMonth = null,
		int? penaltyCountThreshold = null,
		AttendanceMissingPunchBehavior? missingPunchBehavior = null,
		bool? earlyExitEnabled = null,
		int? earlyExitGraceTime = null,
		double? absentThresholdPercentage = null,
		AttendanceCaptureMode? captureMode = null)
	{
		await WithUnitOfWorkAsync(async () =>
		{
			await EnsurePolicyBaselineAsync();
			var policy = (await _attendancePolicyRepository.GetListAsync()).Single(x => x.IsDefault);
			policy.Update(
				policy.WorkCalendarPolicyId,
				policy.Name,
				policy.Status,
				policy.IsDefault,
				captureMode ?? AttendanceCaptureMode.Integrated,
				policy.FullDayThresholdPercentage,
				policy.HalfDayThresholdPercentage,
				absentThresholdPercentage ?? 0,
				missingPunchBehavior ?? AttendanceMissingPunchBehavior.RequiresReview,
				policy.ManualCorrectionAllowed,
				graceTime,
				maxLateAllowedPerMonth ?? 0,
				penaltyType,
				penaltyCountThreshold ?? 0,
				earlyExitEnabled ?? false,
				earlyExitGraceTime ?? 0,
				policy.OvertimeEnabled,
				policy.OvertimeRate,
				policy.MinOvertimeMinutes,
				policy.HolidayWorkBehavior,
				policy.PayrollPreviewEnabled,
				penaltyType == AttendancePenaltyType.SalaryDeduction ? 1m : null);
			await _attendancePolicyRepository.UpdateAsync(policy, autoSave: true);
		});
	}

	private async Task InsertAttendanceAsync(
		Guid employeeId,
		DateOnly attendanceDate,
		EmployeeAttendanceStatusType status,
		TimeOnly? timeIn,
		TimeOnly? timeOut)
	{
		await WithUnitOfWorkAsync(async () =>
		{
			await _employeeAttendanceRepository.InsertAsync(new EmployeeAttendance
			{
				TenantId = _currentTenant.Id,
				EmployeeId = employeeId,
				AttendanceDate = attendanceDate,
				StatusType = status,
				TimeIn = timeIn.HasValue
					? new DateTimeOffset(attendanceDate.Year, attendanceDate.Month, attendanceDate.Day, timeIn.Value.Hour, timeIn.Value.Minute, 0, TimeSpan.Zero)
					: null,
				TimeOut = timeOut.HasValue
					? new DateTimeOffset(attendanceDate.Year, attendanceDate.Month, attendanceDate.Day, timeOut.Value.Hour, timeOut.Value.Minute, 0, TimeSpan.Zero)
					: null
			}, autoSave: true);
		});
	}

	private async Task<AcademicYear> EnsurePolicyBaselineAsync()
	{
		const string academicYearName = "Attendance Import Policy Test 2026";
		var academicYear = (await _academicYearRepository.GetListAsync())
			.FirstOrDefault(x => x.Name == academicYearName);
		if (academicYear == null)
		{
			academicYear = (AcademicYear)Activator.CreateInstance(
				typeof(AcademicYear),
				System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
				binder: null,
				args:
				[
					_guidGenerator.Create(),
					_currentTenant.Id,
					academicYearName,
					new DateTime(2026, 1, 1),
					new DateTime(2026, 12, 31)
				],
				culture: null)!;
			await _academicYearRepository.InsertAsync(academicYear, autoSave: true);
		}

		const string calendarName = "Attendance Import Test Calendar";
		var calendar = (await _workCalendarPolicyRepository.GetListAsync(
				x => x.AcademicYearId == academicYear.Id))
			.FirstOrDefault(x => x.Name == calendarName);
		if (calendar == null)
		{
			calendar = new WorkCalendarPolicy(
				_guidGenerator.Create(),
				_currentTenant.Id,
				academicYear.Id,
				calendarName,
				HrPolicyStatus.Active,
				academicYear.StartDate,
				academicYear.EndDate,
				AttendanceWeeklyOffPattern.Sunday,
				[],
				WorkCalendarHolidaySyncMode.Snapshot);
			await _workCalendarPolicyRepository.InsertAsync(calendar, autoSave: true);
		}

		const string payrollPolicyName = "Attendance Import Test Payroll";
		var payrollPolicyExists = (await _payrollPolicyRepository.GetListAsync(
				x => x.AcademicYearId == academicYear.Id))
			.Any(x => x.Name == payrollPolicyName);
		if (!payrollPolicyExists)
		{
			await _payrollPolicyRepository.InsertAsync(new PayrollPolicy(
				_guidGenerator.Create(),
				_currentTenant.Id,
				academicYear.Id,
				calendar.Id,
				payrollPolicyName,
				HrPolicyStatus.Active,
				isDefault: true,
				DayCalculationType.WorkingDays,
				manualDays: null,
				manualMonthDays: [],
				SaturdayWorkPolicy.FullDay,
				holidayOverrides: [],
				lockedMonthSettings: []), autoSave: true);
		}

		const string attendancePolicyName = "Attendance Import Test Attendance";
		var attendancePolicyExists = (await _attendancePolicyRepository.GetListAsync(
				x => x.AcademicYearId == academicYear.Id))
			.Any(x => x.Name == attendancePolicyName);
		if (!attendancePolicyExists)
		{
			await _attendancePolicyRepository.InsertAsync(new AttendancePolicy(
				_guidGenerator.Create(),
				_currentTenant.Id,
				academicYear.Id,
				calendar.Id,
				attendancePolicyName,
				HrPolicyStatus.Active,
				true,
				AttendanceCaptureMode.Integrated,
				75,
				50,
				0,
				AttendanceMissingPunchBehavior.RequiresReview,
				true,
				0,
				0,
				AttendancePenaltyType.None,
				0,
				false,
				0,
				false,
				null,
				null,
				AttendanceHolidayWorkBehavior.CompOff,
				true), autoSave: true);
		}

		const string leavePolicyName = "Attendance Import Test Leave";
		var leavePolicy = await _leavePolicyRepository.FindByPolicyNameAsync(
			academicYear.Id,
			leavePolicyName);
		if (leavePolicy == null)
		{
			leavePolicy = new LeavePolicy(
				_guidGenerator.Create(),
				_currentTenant.Id,
				academicYear.Id,
				leavePolicyName,
				academicYear.StartDate,
				academicYear.EndDate,
				HrPolicyStatus.Active,
				isDefault: true);
			await _leavePolicyRepository.InsertAsync(leavePolicy, autoSave: true);
		}
		else if (!leavePolicy.IsActive || !leavePolicy.IsDefault)
		{
			leavePolicy.Update(
				leavePolicyName,
				academicYear.StartDate,
				academicYear.EndDate,
				HrPolicyStatus.Active,
				isDefault: true,
				description: null);
			await _leavePolicyRepository.UpdateAsync(leavePolicy, autoSave: true);
		}

		var leavePolicyWithRules = await _leavePolicyRepository.GetWithRulesAsync(leavePolicy.Id);
		var activePaidTypes = leavePolicyWithRules?.Rules
			.Where(x => x.IsActive)
			.Select(x => x.PaidType)
			.ToHashSet() ?? [];
		if (!activePaidTypes.Contains(LeavePaidType.Paid))
		{
			await _leavePolicyRuleRepository.InsertAsync(CreateLeavePolicyRule(
				leavePolicy.Id,
				LeavePaidType.Paid), autoSave: true);
		}

		if (!activePaidTypes.Contains(LeavePaidType.Unpaid))
		{
			await _leavePolicyRuleRepository.InsertAsync(CreateLeavePolicyRule(
				leavePolicy.Id,
				LeavePaidType.Unpaid), autoSave: true);
		}

		return academicYear;
	}

	private LeavePolicyRule CreateLeavePolicyRule(Guid leavePolicyId, LeavePaidType paidType) =>
		new(
			_guidGenerator.Create(),
			_currentTenant.Id,
			leavePolicyId,
			paidType,
			paidType == LeavePaidType.Paid
				? LeaveEntitlementMode.Limited
				: LeaveEntitlementMode.Unlimited,
			LeaveAccrualPolicyType.Yearly,
			paidType == LeavePaidType.Paid ? 30 : null,
			carryForward: false,
			carryForwardLimit: null,
			encashable: false,
			encashmentTiming: null,
			requiresApproval: true,
			minNoticeDays: 0,
			maxDaysPerRequest: 30,
			allowHalfDay: true,
			attachmentRequiredAfterDays: null,
			allowNegativeBalance: false,
			isActive: true);

	private static string BuildPhoneNumber() => $"90{Random.Shared.Next(10000000, 99999999)}";

	private static string BuildEmail(string prefix) => $"{prefix}.{Guid.NewGuid():N}@test.com";

	private static byte[] BuildCsv(params string[] lines) => Encoding.UTF8.GetBytes(string.Join(Environment.NewLine, lines));

	private static byte[] BuildXlsxFile(params (string AttendanceDate, string EmployeeCode, string TimeIn, string TimeOut, string Status, string Remarks, string EmployeeName, string ContactNo)[] rows)
	{
		using var workbook = new XLWorkbook();
		var sheet = workbook.Worksheets.Add("AttendanceImport");
		sheet.Cell(1, 1).Value = "Attendance Date";
		sheet.Cell(1, 2).Value = "Employee Code";
		sheet.Cell(1, 3).Value = "Time In";
		sheet.Cell(1, 4).Value = "Time Out";
		sheet.Cell(1, 5).Value = "Status";
		sheet.Cell(1, 6).Value = "Remarks";
		sheet.Cell(1, 7).Value = "Employee Name";
		sheet.Cell(1, 8).Value = "Contact No";

		for (var index = 0; index < rows.Length; index++)
		{
			var row = rows[index];
			var target = index + 2;
			sheet.Cell(target, 1).Value = row.AttendanceDate;
			sheet.Cell(target, 2).Value = row.EmployeeCode;
			sheet.Cell(target, 3).Value = row.TimeIn;
			sheet.Cell(target, 4).Value = row.TimeOut;
			sheet.Cell(target, 5).Value = row.Status;
			sheet.Cell(target, 6).Value = row.Remarks;
			sheet.Cell(target, 7).Value = row.EmployeeName;
			sheet.Cell(target, 8).Value = row.ContactNo;
		}

		using var stream = new System.IO.MemoryStream();
		workbook.SaveAs(stream);
		return stream.ToArray();
	}
}






