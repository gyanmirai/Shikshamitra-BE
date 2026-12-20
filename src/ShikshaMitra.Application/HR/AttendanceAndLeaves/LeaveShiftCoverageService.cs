using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class LeaveShiftCoverageService(
	EmployeeShiftResolver shifts,
	IAcademicYearRepository academicYears,
	IEmployeeLeaveRepository leaves,
	IRepository<EmployeeAttendance, Guid> attendance,
	HrAttendanceTimeZoneStore timeZones,
	HrAttendanceRolloutSettingsReader rollout,
	LeaveActorAccessService actors) : ITransientDependency
{
	public async Task<LeaveHalfDayCapabilityDto> GetCapabilityAsync(Guid? employeeId, bool selfService)
	{
		await actors.ResolveMarkedCreateTargetAsync(employeeId, selfService);
		return new LeaveHalfDayCapabilityDto(await IsEnabledAsync());
	}

	public async Task<LeaveHalfDayPreviewDto> GetCreatePreviewAsync(
		Guid academicYearId, DateOnly date, string selection, Guid? employeeId, bool selfService)
	{
		var targetId = await actors.ResolveMarkedCreateTargetAsync(employeeId, selfService);
		var year = await academicYears.FindAsync(academicYearId)
			?? throw new EntityNotFoundException(typeof(AcademicYear), academicYearId);
		if (date < DateOnly.FromDateTime(year.StartDate) || date > DateOnly.FromDateTime(year.EndDate))
			throw new BusinessException(HRErrorCodes.LeaveDatesOutsideAcademicYear);

		await EnsureEnabledAsync();
		return ToPreview(await ResolveAsync(targetId, date, ParseHalf(selection)));
	}

	public async Task<LeaveHalfDayPreviewDto> GetApprovalPreviewAsync(Guid leaveRequestId)
	{
		using var tracking = leaves.DisableTracking();
		var leave = await leaves.FindWithoutDetailsAsync(leaveRequestId)
			?? throw new EntityNotFoundException(typeof(EmployeeLeave), leaveRequestId);
		await actors.EnsureMarkedApproverAsync(leave.EmployeeId);
		if (leave.Status is not (EmployeeLeaveStatusType.Pending or EmployeeLeaveStatusType.Reviewed))
			throw new BusinessException(HRErrorCodes.LeaveConflictTerminalState);

		await EnsureEnabledAsync();
		return ToPreview(await ResolveAsync(leave.EmployeeId, leave.StartDateOnly,
			leave.ShiftHalf ?? throw new BusinessException(HRErrorCodes.LeaveHalfDayConfirmationRequired)));
	}

	internal async Task<HalfDayLeaveWindowResolver.Window> ResolveAsync(Guid employeeId, DateOnly date, LeaveShiftHalf half)
	{
		var assignment = await shifts.FindAsync(employeeId, date)
			?? throw new BusinessException(HRErrorCodes.LeaveHalfDayShiftRequired);
		using var tracking = attendance.DisableTracking();
		var attendanceRow = await attendance.FindAsync(row => row.EmployeeId == employeeId && row.AttendanceDate == date);
		var approvedLeaves = await leaves.GetApprovedAttendanceLeaveRowsForDateAsync([employeeId], date);
		var approvedHalfDay = approvedLeaves.SingleOrDefault(leave => leave.HasShiftRelativeEvidence);
		var zone = await timeZones.ResolveAsync(attendanceRow, approvedHalfDay);
		return HalfDayLeaveWindowResolver.Resolve(assignment, date, half, zone.Zone!, zone.Key);
	}

	internal async Task<bool> IsEnabledAsync() => (await rollout.ReadAsync()).CanWriteShiftRelativeHalfDays;

	internal async Task EnsureEnabledAsync()
	{
		if (!await IsEnabledAsync())
			throw new BusinessException(HRErrorCodes.LeaveHalfDayWritesDisabled);
	}

	internal static LeaveShiftHalf ParseHalf(string? selection) => selection switch
	{
		"first" => LeaveShiftHalf.First,
		"second" => LeaveShiftHalf.Second,
		_ => throw new BusinessException(HRErrorCodes.LeaveHalfDayConfirmationRequired)
	};

	internal static string? FormatHalf(LeaveShiftHalf? half) => half switch
	{
		LeaveShiftHalf.First => "first",
		LeaveShiftHalf.Second => "second",
		_ => null
	};

	internal static string? FormatClock(TimeOnly? value) => value?.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

	internal static void EnsureConfirmationFields(LeaveHalfDayConfirmationDto? provided, DateOnly? date)
	{
		if (provided is null || date is null || string.IsNullOrWhiteSpace(provided.ShiftHalf) ||
			string.IsNullOrWhiteSpace(provided.ConfirmedSchoolTimeZoneId) ||
			string.IsNullOrWhiteSpace(provided.ConfirmedLeaveStart) || string.IsNullOrWhiteSpace(provided.ConfirmedLeaveEnd) ||
			string.IsNullOrWhiteSpace(provided.ConfirmedExpectedWorkStart) || string.IsNullOrWhiteSpace(provided.ConfirmedExpectedWorkEnd))
			throw new BusinessException(HRErrorCodes.LeaveHalfDayConfirmationRequired);
	}

	internal static void Confirm(HalfDayLeaveWindowResolver.Window window, LeaveHalfDayConfirmationDto provided, DateOnly? date)
	{
		var preview = ToPreview(window);
		if (preview.Date != date || preview.ShiftHalf != provided.ShiftHalf ||
			preview.SchoolTimeZoneId != provided.ConfirmedSchoolTimeZoneId ||
			preview.LeaveStart != provided.ConfirmedLeaveStart || preview.LeaveEnd != provided.ConfirmedLeaveEnd ||
			preview.ExpectedWorkStart != provided.ConfirmedExpectedWorkStart || preview.ExpectedWorkEnd != provided.ConfirmedExpectedWorkEnd)
			throw new BusinessException(HRErrorCodes.LeaveHalfDayPreviewStale).WithData("currentPreview", preview);
	}

	private static LeaveHalfDayPreviewDto ToPreview(HalfDayLeaveWindowResolver.Window window) => new(
		window.Date, FormatHalf(window.Half)!, window.SchoolTimeZoneId,
		FormatClock(window.Half == LeaveShiftHalf.First ? window.LeaveStart : window.ExpectedWorkStart)!,
		FormatClock(window.Half == LeaveShiftHalf.Second ? window.LeaveEnd : window.ExpectedWorkEnd)!,
		FormatClock(window.LeaveStart)!, FormatClock(window.LeaveEnd)!,
		FormatClock(window.ExpectedWorkStart)!, FormatClock(window.ExpectedWorkEnd)!, true);
}
