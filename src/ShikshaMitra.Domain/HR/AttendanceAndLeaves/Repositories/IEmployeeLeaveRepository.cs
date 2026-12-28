using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public record LeaveManagementListFilters(
	Guid AcademicYearId,
	EmployeeLeaveStatusType? Status,
	Guid? LeavePolicyId,
	LeavePaidType? PaidType,
	Guid? MediumStageId = null,
	bool CreditPending = false);

public sealed class LeaveReadTarget
{
	public Guid Id { get; init; }
	public Guid EmployeeId { get; init; }
	public bool IsMarked { get; init; }

	public static readonly Expression<Func<EmployeeLeave, LeaveReadTarget>> Projection = leave => new LeaveReadTarget
	{
		Id = leave.Id,
		EmployeeId = leave.EmployeeId,
		IsMarked = leave.ShiftHalf.HasValue || leave.ApprovedLeaveStart.HasValue || leave.ApprovedLeaveEnd.HasValue ||
			leave.ApprovedExpectedWorkStart.HasValue || leave.ApprovedExpectedWorkEnd.HasValue ||
			leave.ApprovedSchoolTimeZoneId != null || leave.ApprovedShiftAssignmentId.HasValue
	};

}

public record PayrollApprovedLeaveRow(
	Guid EmployeeId,
	DateTimeOffset StartDate,
	DateTimeOffset EndDate,
	bool HalfDay,
	LeavePaidType? ApprovedPaidType,
	LeavePaidType PolicyPaidType, string PayrollCategory = "PAID");

public record ApprovedAttendanceLeaveRow(
	Guid LeaveId,
	Guid EmployeeId,
	bool HalfDay,
	DateTimeOffset StartDate,
	DateTimeOffset EndDate,
	bool HasShiftRelativeEvidence = false,
	string? ApprovedSchoolTimeZoneId = null,
	TimeOnly? ApprovedLeaveStart = null,
	TimeOnly? ApprovedLeaveEnd = null,
	TimeOnly? ApprovedExpectedWorkStart = null,
	TimeOnly? ApprovedExpectedWorkEnd = null,
	LeaveShiftHalf? ShiftHalf = null);

public record LeavePaidTypeBalanceUnits(
	LeavePaidType PaidType,
	decimal ApprovedDays,
	decimal PendingDays,
	decimal PendingCreditDays = 0m);

public record LeaveBalanceUnitRow(
	Guid EmployeeId,
	LeavePaidType PaidType,
	EmployeeLeaveStatusType Status,
	decimal ApprovedLeaveUnits,
	DateTimeOffset StartDate,
	DateTimeOffset EndDate,
	bool HalfDay,
	Guid? AcademicYearId,
	decimal PendingCreditUnits = 0m);

public interface IEmployeeLeaveRepository : IRepository<EmployeeLeave, Guid>
{
	Task<EmployeeLeave?> FindWithoutDetailsAsync(Guid id, CancellationToken cancellationToken = default);
	Task<LeaveReadTarget?> FindReadTargetAsync(Guid id, CancellationToken cancellationToken = default);

	/// <summary>Untracked leave of the given staff. A null scope allows everyone and an empty scope allows nobody.</summary>
	Task<IQueryable<EmployeeLeave>> GetStaffReadQueryAsync(
		IReadOnlyCollection<Guid>? employeeIds,
		IReadOnlyCollection<Guid>? markedEmployeeIds);

    Task<bool> HasOverlappingLeaveAsync(
        Guid employeeId,
        DateOnly startDate,
        DateOnly endDate,
        Guid? excludeLeaveId = null);

	Task<List<LeaveBalanceUnitRow>> GetAnnualBalanceRowsAsync(
		Guid employeeId,
		Guid academicYearId,
		IReadOnlyCollection<LeavePaidType> paidTypes,
		CancellationToken cancellationToken = default);

	Task<IReadOnlySet<Guid>> GetReferencedRuleIdsAsync(
		IReadOnlyCollection<Guid> leavePolicyRuleIds,
		CancellationToken cancellationToken = default);

	Task<List<PayrollApprovedLeaveRow>> GetApprovedPayrollLeaveRowsAsync(
		IReadOnlyCollection<Guid> employeeIds,
		DateTimeOffset rangeStart,
		DateTimeOffset rangeEnd,
		CancellationToken cancellationToken = default);

	Task<List<ApprovedAttendanceLeaveRow>> GetApprovedAttendanceLeaveRowsForDateAsync(
		IReadOnlyCollection<Guid> employeeIds,
		DateOnly attendanceDate,
		CancellationToken cancellationToken = default);

	Task<(int TotalCount, List<Guid> PageIds)> GetPagedIdsForManagementListAsync(
		DateTime rangeStart,
		DateTime rangeEnd,
		LeaveManagementListFilters filters,
		string? search,
		int skip,
		int take,
		Guid? employeeId = null,
		IReadOnlyCollection<Guid>? employeeIds = null,
		IReadOnlyCollection<Guid>? markedEmployeeIds = null,
		CancellationToken cancellationToken = default);

	Task<(int TotalCount, List<Guid> PageIds)> GetPagedIdsForCalendarAsync(
		DateOnly rangeStart,
		DateOnly rangeEnd,
		LeaveManagementListFilters filters,
		string? search,
		int skip,
		int take,
		Guid? employeeId = null,
		IReadOnlyCollection<Guid>? employeeIds = null,
		IReadOnlyCollection<Guid>? markedEmployeeIds = null,
		CancellationToken cancellationToken = default);
}
