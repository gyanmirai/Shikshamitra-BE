using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

internal sealed class LeaveManagementPageRow
{
	public required Guid Id { get; init; }
	public required int PublicId { get; init; }
	public required Guid? CreatorId { get; init; }
	public required DateTime CreationTime { get; init; }
	public required Guid EmployeeId { get; init; }
	public required Employee? Employee { get; init; }
	public required Guid LeavePolicyId { get; init; }
	public required Guid? AcademicYearId { get; init; }
	public required string? AcademicYearName { get; init; }
	public required LeavePaidType PaidType { get; init; }
	public required DateOnly StartDateOnly { get; init; }
	public required DateOnly EndDateOnly { get; init; }
	public DateTime StartDate => StartDateOnly.ToDateTime(TimeOnly.MinValue);
	public DateTime EndDate => EndDateOnly.ToDateTime(TimeOnly.MinValue);
	public required bool HalfDay { get; init; }
	public required LeaveHalfDaySession? HalfDaySession { get; init; }
	public LeaveShiftHalf? ShiftHalf { get; init; }
	public TimeOnly? ApprovedLeaveStart { get; init; }
	public TimeOnly? ApprovedLeaveEnd { get; init; }
	public TimeOnly? ApprovedExpectedWorkStart { get; init; }
	public TimeOnly? ApprovedExpectedWorkEnd { get; init; }
	public string? ApprovedSchoolTimeZoneId { get; init; }
	public required decimal ApprovedLeaveUnits { get; init; }
	public bool CreditPending { get; init; }
	public required string? Description { get; init; }
	public required string? RejectionReason { get; init; }
	public string? ApprovalRemarks { get; init; }
	public required EmployeeLeaveStatusType Status { get; init; }
	public required bool HasAttachment { get; init; }
}

internal static partial class LeaveManagementProjection
{
	public static readonly Expression<Func<EmployeeLeave, LeaveManagementPageRow>> Row = x =>
		new LeaveManagementPageRow
		{
			Id = x.Id,
			PublicId = x.PublicId,
			CreatorId = x.CreatorId,
			CreationTime = x.CreationTime,
			EmployeeId = x.EmployeeId,
			Employee = x.Employee,
			LeavePolicyId = x.LeavePolicyId,
			AcademicYearId = x.LeavePolicy != null ? x.LeavePolicy.AcademicYearId : null,
			AcademicYearName = x.LeavePolicy != null && x.LeavePolicy.AcademicYear != null ? x.LeavePolicy.AcademicYear.Name : null,
			PaidType = x.PaidType,
			StartDateOnly = x.StartDateOnly,
			EndDateOnly = x.EndDateOnly,
			HalfDay = x.HalfDay,
			HalfDaySession = x.HalfDaySession,
			ShiftHalf = x.ShiftHalf,
			ApprovedLeaveStart = x.ApprovedLeaveStart,
			ApprovedLeaveEnd = x.ApprovedLeaveEnd,
			ApprovedExpectedWorkStart = x.ApprovedExpectedWorkStart,
			ApprovedExpectedWorkEnd = x.ApprovedExpectedWorkEnd,
			ApprovedSchoolTimeZoneId = x.ApprovedSchoolTimeZoneId,
			ApprovedLeaveUnits = x.ApprovedLeaveUnits,
			CreditPending = x.PendingCreditUnits > 0m,
			Description = x.Description,
			RejectionReason = x.RejectionReason,
			ApprovalRemarks = x.ApprovalRemarks,
			Status = x.Status,
			HasAttachment = x.Attachment != null
		};

	public static LeaveManagementDto ToManagementDto(
		LeaveManagementPageRow leave,
		(string Name, string? EmployeeCode) submitter,
		LeaveManagementUnits units) =>
		WithShiftCoverage(new LeaveManagementDto
		{
			Id = leave.Id,
			PublicId = leave.PublicId,
			AppliedDate = leave.CreationTime,
			EmployeeId = leave.EmployeeId,
			Name = leave.Employee?.EmployeeNameWithFather ?? "Unknown",
			EmployeeIdentifier = leave.Employee?.EmployeeCode ?? "Unknown",
			SubmittedByName = submitter.Name,
			SubmittedByEmployeeCode = submitter.EmployeeCode,
			PaidType = ToPaidType(leave.PaidType),
			StartDate = leave.StartDate,
			EndDate = leave.EndDate,
			TotalDays = units.TotalDays,
			HalfDay = leave.HalfDay,
			HalfDaySession = leave.HalfDaySession,
			ApprovedLeaveUnits = units.ApprovedLeaveUnits,
			CreditPending = leave.CreditPending,
			MediumStageName = string.Empty,
			Description = leave.Description ?? "",
			Remarks = leave.RejectionReason ?? leave.ApprovalRemarks,
			Status = ToApiStatus(leave.Status)
		}, leave);

	public static LeaveManagementCalendarItemDto ToCalendarItemDto(
		LeaveManagementPageRow leave,
		IReadOnlyDictionary<Guid, (Guid MediumStageId, string MediumStageName)> employeeMediumStageLookup,
		LeaveManagementUnits units)
	{
		(Guid MediumStageId, string MediumStageName)? mediumStage = null;
		if (leave.Employee?.UserId is Guid userId &&
		    employeeMediumStageLookup.TryGetValue(userId, out var resolvedMediumStage))
		{
			mediumStage = resolvedMediumStage;
		}

		return WithShiftCoverage(new LeaveManagementCalendarItemDto
		{
			MediumStageId = mediumStage?.MediumStageId,
			Id = leave.Id,
			PublicId = leave.PublicId,
			EmployeeId = leave.EmployeeId,
			EmployeeName = leave.Employee?.EmployeeNameWithFather ?? "Unknown",
			EmployeeCode = leave.Employee?.EmployeeCode ?? "Unknown",
			PaidType = ToPaidType(leave.PaidType),
			StartDate = leave.StartDate,
			EndDate = leave.EndDate,
			TotalDays = units.TotalDays,
			HalfDay = leave.HalfDay,
			HalfDaySession = leave.HalfDaySession,
			ApprovedLeaveUnits = units.ApprovedLeaveUnits,
			Status = ToApiStatus(leave.Status),
			MediumStageName = mediumStage?.MediumStageName ?? string.Empty
		}, leave);
	}

	public static LeaveRequestDetailsDto ToDetailsDto(
		LeaveManagementPageRow leave,
		(string Name, string? EmployeeCode) submitter,
		LeaveManagementUnits units) =>
		WithShiftCoverage(new LeaveRequestDetailsDto
		{
			AppliedDate = leave.CreationTime,
			Id = leave.Id,
			PublicId = leave.PublicId,
			MediumStageId = Guid.Empty,
			MediumStageName = string.Empty,
			EmployeeId = leave.EmployeeId,
			EmployeeName = leave.Employee?.EmployeeNameWithFather ?? "Unknown",
			EmployeeCode = leave.Employee?.EmployeeCode ?? "Unknown",
			SubmittedByName = submitter.Name,
			SubmittedByEmployeeCode = submitter.EmployeeCode,
			LeavePolicyId = leave.LeavePolicyId,
			PaidType = ToPaidType(leave.PaidType),
			StartDate = leave.StartDate,
			EndDate = leave.EndDate,
			TotalDays = units.TotalDays,
			HalfDay = leave.HalfDay,
			HalfDaySession = leave.HalfDaySession,
			ApprovedLeaveUnits = units.ApprovedLeaveUnits,
			Description = leave.Description ?? "",
			AttachmentUrl = leave.HasAttachment ? $"/api/leave-management/{leave.Id}/attachment" : null,
			Remarks = leave.RejectionReason ?? leave.ApprovalRemarks,
			Status = ToApiStatus(leave.Status)
		}, leave);

	private static T WithShiftCoverage<T>(T result, LeaveManagementPageRow leave) where T : LeaveShiftCoverageDto
	{
		result.ShiftHalf = LeaveShiftCoverageService.FormatHalf(leave.ShiftHalf);
		result.ApprovedLeaveStart = LeaveShiftCoverageService.FormatClock(leave.ApprovedLeaveStart);
		result.ApprovedLeaveEnd = LeaveShiftCoverageService.FormatClock(leave.ApprovedLeaveEnd);
		result.ApprovedExpectedWorkStart = LeaveShiftCoverageService.FormatClock(leave.ApprovedExpectedWorkStart);
		result.ApprovedExpectedWorkEnd = LeaveShiftCoverageService.FormatClock(leave.ApprovedExpectedWorkEnd);
		result.ApprovedSchoolTimeZoneId = leave.ApprovedSchoolTimeZoneId;
		return result;
	}

	private static string ToApiStatus(EmployeeLeaveStatusType status) => status.ToString().ToUpperInvariant();

	private static string ToPaidType(LeavePaidType paidType) =>
		paidType == LeavePaidType.Paid ? "Paid" : "Unpaid";
}

internal sealed record LeaveManagementUnits(decimal TotalDays, decimal ApprovedLeaveUnits);
