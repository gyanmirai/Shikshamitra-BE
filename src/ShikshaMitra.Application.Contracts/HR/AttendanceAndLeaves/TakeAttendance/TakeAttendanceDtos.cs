using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using FluentValidation;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;

public enum TakeAttendanceStatus
{
	NotMarked = 0,
	Present = 1,
	Absent = 2,
	HalfDay = 3,
	OnLeave = 4
}

public class GetTakeAttendanceDayInput : PagedAndSortedResultRequestDto
{
	public string AttendanceDate { get; set; } = string.Empty;
	public string? Department { get; set; }
	public bool? IsTeaching { get; set; }
	public Guid? RoleId { get; set; }
	public string? Search { get; set; }
}

public class TakeAttendanceDayResponse
{
	public int TotalCount { get; set; }
	public DateOnly Date { get; set; }
	public bool IsDayLocked { get; set; }
	public bool IsHoliday { get; set; }
	public string CaptureMode { get; set; } = "integrated";
	public string? HolidayName { get; set; }
	public string? HolidayReason { get; set; }
	public Guid? LockedByUserId { get; set; }
	public DateTime? LockedAt { get; set; }
	public TakeAttendanceSummaryDto Summary { get; set; } = new();
	public IReadOnlyList<TakeAttendanceEmployeeRowDto> Items { get; set; } = Array.Empty<TakeAttendanceEmployeeRowDto>();
}

public class TakeAttendanceSummaryDto
{
	public int Present { get; set; }
	public int HalfDay { get; set; }
	public int Absent { get; set; }
	public int OnLeave { get; set; }
	public int NotMarked { get; set; }
	public int OnHoliday { get; set; }
}

public class TakeAttendanceEmployeeRowDto
{
	public Guid EmployeeId { get; set; }
	public bool IsOwnAttendance { get; set; }
	public bool CanEditOwnAttendance { get; set; }
	public bool IsTeaching { get; set; }
	public string FullName { get; set; } = string.Empty;
	public string EmployeeCode { get; set; } = string.Empty;
	public string? Department { get; set; }
	public string DateIso { get; set; } = string.Empty;
	public string? InTime { get; set; }
	public string? OutTime { get; set; }
	public string? SchoolLocalTimeIn { get; set; }
	public string? SchoolLocalTimeOut { get; set; }
	public string? ShiftName { get; set; }
	public string? ShiftStartTime { get; set; }
	public string? ShiftEndTime { get; set; }
	public string? Remarks { get; set; }
	public string CaptureMode { get; set; } = "integrated";
	public string Source { get; set; } = "manual";
	public List<string> Warnings { get; set; } = [];
	public List<string> Errors { get; set; } = [];
	public bool IsHoliday { get; set; }
	public string? HolidayName { get; set; }
	public string? HolidayReason { get; set; }
	public string? HolidayWorkReason { get; set; }
	public bool IsApprovedLeave { get; set; }
	public Guid? ApprovedLeaveId { get; set; }
	public string? ApprovedLeaveKind { get; set; }
	public string? ApprovedLeaveLabel { get; set; }
	public string? ApprovedExpectedWorkStart { get; set; }
	public string? ApprovedExpectedWorkEnd { get; set; }
	public bool HasApprovedShiftRelativeHalfDay { get; set; }
	public bool HasSavedAttendance { get; set; }
	/// <summary>The attendance policy does not allow this mark to be entered or changed by hand.</summary>
	public bool ManualCorrectionBlocked { get; set; }
	public bool RequiresExplicitPunchEdit { get; set; }
	public TakeAttendanceStatus Status { get; set; } = TakeAttendanceStatus.NotMarked;
}

public class TakeAttendanceSaveInput
{
	public string AttendanceDate { get; set; } = string.Empty;
	public string? SelfEditReason { get; set; }
	public List<TakeAttendanceSaveEntryDto> Entries { get; set; } = [];
}

public class TakeAttendanceSaveEntryDto : AttendancePunchCommandDto
{
	public Guid EmployeeId { get; set; }
	/// <summary>Required to record or change work on a day that is a holiday for this person.</summary>
	public string? HolidayWorkReason { get; set; }
}

public abstract class AttendancePunchCommandDto
{
	private string? statusWire;
	private string? inTime;
	private string? outTime;
	private string? remarks;
	private AttendancePunchEditDto? inPunchEdit;
	private AttendancePunchEditDto? outPunchEdit;

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? StatusWire { get => statusWire; set { statusWire = value; HasStatusWire = true; } }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? InTime { get => inTime; set { inTime = value; HasLegacyPunch = true; } }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? OutTime { get => outTime; set { outTime = value; HasLegacyPunch = true; } }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public AttendancePunchEditDto? InPunchEdit { get => inPunchEdit; set { inPunchEdit = value; HasPunchEdit = true; } }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public AttendancePunchEditDto? OutPunchEdit { get => outPunchEdit; set { outPunchEdit = value; HasPunchEdit = true; } }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Remarks { get => remarks; set { remarks = value; HasRemarks = true; } }

	[JsonIgnore] public bool HasStatusWire { get; private set; }
	[JsonIgnore] public bool HasLegacyPunch { get; private set; }
	[JsonIgnore] public bool HasPunchEdit { get; private set; }
	[JsonIgnore] public bool HasRemarks { get; private set; }
}

public class TakeAttendanceSaveOutput
{
	public int UpsertedCount { get; set; }
}

public class TakeAttendanceSaveInputValidator : AbstractValidator<TakeAttendanceSaveInput>
{
	public TakeAttendanceSaveInputValidator()
	{
		RuleFor(x => x.AttendanceDate).NotEmpty().MaximumLength(30);
		RuleFor(x => x.Entries).NotNull().Must(x => x.Count > 0);
		RuleForEach(x => x.Entries).SetValidator(new TakeAttendanceSaveEntryDtoValidator());
	}
}

public class TakeAttendanceSaveEntryDtoValidator : AbstractValidator<TakeAttendanceSaveEntryDto>
{
	public TakeAttendanceSaveEntryDtoValidator()
	{
		RuleFor(x => x.EmployeeId).NotEmpty();
		RuleFor(x => x.StatusWire).NotEmpty().MaximumLength(20).When(x => x.HasStatusWire || !x.HasPunchEdit);
		RuleFor(x => x.InTime).MaximumLength(40);
		RuleFor(x => x.OutTime).MaximumLength(40);
		RuleFor(x => x.Remarks).MaximumLength(500);
		RuleFor(x => x.HolidayWorkReason).MaximumLength(256);
	}
}
