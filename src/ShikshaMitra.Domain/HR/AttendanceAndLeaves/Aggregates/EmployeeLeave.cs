using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class EmployeeLeave : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }

	public int PublicId { get; private set; }

	public Guid EmployeeId { get; private set; }
	public Guid LeavePolicyId { get; private set; }
	public Guid LeavePolicyRuleId { get; private set; }
	public LeavePaidType PaidType { get; private set; }
	public bool HalfDay { get; private set; }
	public LeaveHalfDaySession? HalfDaySession { get; private set; }
	public LeaveShiftHalf? ShiftHalf { get; private set; }
	public TimeOnly? ApprovedLeaveStart { get; private set; }
	public TimeOnly? ApprovedLeaveEnd { get; private set; }
	public TimeOnly? ApprovedExpectedWorkStart { get; private set; }
	public TimeOnly? ApprovedExpectedWorkEnd { get; private set; }
	public string? ApprovedSchoolTimeZoneId { get; private set; }
	public Guid? ApprovedShiftAssignmentId { get; private set; }
	public bool HasShiftRelativeEvidence => ShiftHalf.HasValue || ApprovedLeaveStart.HasValue ||
		ApprovedLeaveEnd.HasValue || ApprovedExpectedWorkStart.HasValue || ApprovedExpectedWorkEnd.HasValue ||
		ApprovedSchoolTimeZoneId != null || ApprovedShiftAssignmentId.HasValue;
	public DateTimeOffset StartDate { get; private set; }
	public DateTimeOffset EndDate { get; private set; }
	public DateOnly StartDateOnly { get; private set; }
	public DateOnly EndDateOnly { get; private set; }
	public EmployeeLeaveStatusType Status { get; private set; }
	public LeavePaidType? ApprovedPaidType { get; private set; }
	/// <summary>Units charged to the balance, after any approved credit.</summary>
	public decimal ApprovedLeaveUnits { get; private set; }
	public decimal PendingCreditUnits { get; private set; }
	public decimal CreditedLeaveUnits { get; private set; }
	public string? Description { get; private set; }
	public string? RejectionReason { get; private set; }
	public string? ApprovalRemarks { get; private set; }
	public Employee? Employee { get; private set; }
	public LeavePolicy? LeavePolicy { get; private set; }
	public LeavePolicyRule? LeavePolicyRule { get; private set; }

	public byte[]? Attachment { get; set; }

	private EmployeeLeave() { }

	internal EmployeeLeave(
		Guid id,
		Guid? tenantId,
		Guid employeeId,
		Guid leavePolicyId,
		Guid leavePolicyRuleId,
		LeavePaidType paidType,
		bool halfDay,
		DateTimeOffset startDate,
		DateTimeOffset endDate,
		string description, string rejectionReason, LeaveHalfDaySession? halfDaySession = null,
		LeaveShiftHalf? shiftHalf = null) : base(id)
	{
		if (halfDaySession is { } session && (!halfDay || !Enum.IsDefined(session)))
			throw new BusinessException(HRErrorCodes.LeaveHalfDaySessionInvalid);
		if (shiftHalf is { } selectedHalf && (!halfDay || !Enum.IsDefined(selectedHalf) || halfDaySession.HasValue))
			throw new BusinessException(HRErrorCodes.LeaveHalfDayBoundaryInvalid);
		if ((halfDaySession.HasValue || shiftHalf.HasValue) && startDate.Date != endDate.Date)
			throw new BusinessException(HRErrorCodes.LeaveHalfDayMustBeSingleDate);

		TenantId = tenantId;
		EmployeeId = Check.NotNull(employeeId, nameof(employeeId));
		LeavePolicyId = Check.NotNull(leavePolicyId, nameof(leavePolicyId));
		LeavePolicyRuleId = Check.NotNull(leavePolicyRuleId, nameof(leavePolicyRuleId));
		PaidType = paidType;
		HalfDay = halfDay;
		HalfDaySession = halfDaySession;
		ShiftHalf = shiftHalf;
		// Leave is a school calendar date. Preserve the supplied day across offsets.
		StartDate = new DateTimeOffset(startDate.Date, TimeSpan.Zero);
		EndDate = new DateTimeOffset(endDate.Date, TimeSpan.Zero);
		StartDateOnly = DateOnly.FromDateTime(startDate.Date);
		EndDateOnly = DateOnly.FromDateTime(endDate.Date);
		Description = description;
		RejectionReason = rejectionReason;
		Status = EmployeeLeaveStatusType.Pending;
	}

	internal EmployeeLeave UpdateLeaveStatus(EmployeeLeaveStatusType status, string? rejectionReason)
	{
		Status = status;
		RejectionReason = rejectionReason;
		return this;
	}

	internal EmployeeLeave SetApprovalPayrollSnapshot(LeavePaidType paidType, decimal approvedLeaveUnits)
	{
		if (approvedLeaveUnits < 0)
		{
			throw new BusinessException(HRErrorCodes.LeaveNoBusinessDaysInRange);
		}

		ApprovedPaidType = paidType;
		ApprovedLeaveUnits = approvedLeaveUnits;
		return this;
	}

	internal void RecordApproval(LeavePaidType paidType, decimal approvedLeaveUnits, HalfDayLeaveWindowResolver.Window? window, string? remarks = null)
	{
		if (ShiftHalf.HasValue != (window is not null))
			throw new BusinessException(HRErrorCodes.LeaveHalfDayBoundaryInvalid);
		if (approvedLeaveUnits <= 0)
			throw new BusinessException(HRErrorCodes.LeaveNoBusinessDaysInRange);
		if (window is not null)
			SetApprovedShiftWindow(window);

		SetApprovalPayrollSnapshot(paidType, approvedLeaveUnits);
		UpdateLeaveStatus(EmployeeLeaveStatusType.Approved, null);
		ApprovalRemarks = string.IsNullOrWhiteSpace(remarks) ? null : remarks.Trim();
	}

	private void SetApprovedShiftWindow(HalfDayLeaveWindowResolver.Window window)
	{
		if (!HalfDay || ShiftHalf != window.Half || EmployeeId != window.EmployeeId || TenantId != window.TenantId ||
			StartDateOnly != window.Date || EndDateOnly != window.Date || ApprovedShiftAssignmentId.HasValue)
		{
			throw new BusinessException(HRErrorCodes.LeaveHalfDayBoundaryInvalid);
		}

		ApprovedLeaveStart = window.LeaveStart;
		ApprovedLeaveEnd = window.LeaveEnd;
		ApprovedExpectedWorkStart = window.ExpectedWorkStart;
		ApprovedExpectedWorkEnd = window.ExpectedWorkEnd;
		ApprovedSchoolTimeZoneId = window.SchoolTimeZoneId;
		ApprovedShiftAssignmentId = window.AssignmentId;
	}

	internal EmployeeLeave Cancel(bool allowApproved = false)
	{
		if (Status == EmployeeLeaveStatusType.Approved && allowApproved)
		{
			Status = EmployeeLeaveStatusType.Cancelled;
			return this;
		}

		if (Status != EmployeeLeaveStatusType.Pending && Status != EmployeeLeaveStatusType.Reviewed)
		{
			throw new BusinessException(HRErrorCodes.LeaveNotCancellable);
		}

		Status = EmployeeLeaveStatusType.Cancelled;
		return this;
	}

	public static EmployeeLeave Create(
		Guid id,
		Guid? tenantId,
		Guid employeeId,
		Guid leavePolicyId,
		Guid leavePolicyRuleId,
		LeavePaidType paidType,
		DateTimeOffset startDate,
		DateTimeOffset endDate,
		string description,
		bool halfDay = false,
		LeaveHalfDaySession? halfDaySession = null,
		LeaveShiftHalf? shiftHalf = null)
	{
		return new EmployeeLeave(id, tenantId, employeeId, leavePolicyId, leavePolicyRuleId, paidType, halfDay,
			startDate, endDate, description, null!, halfDaySession, shiftHalf);
	}
}
