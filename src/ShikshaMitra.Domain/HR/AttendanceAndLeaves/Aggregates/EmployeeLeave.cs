using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class EmployeeLeave : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }

	/// <summary>
	/// Stable, auto-increment public ID used for API routes and display.
	/// DB-generated identity to ensure uniqueness and scalability.
	/// </summary>
	public int PublicId { get; private set; }

	public Guid EmployeeId { get; private set; }
	public Guid LeavePolicyId { get; private set; }
	public Guid LeavePolicyRuleId { get; private set; }
	public LeavePaidType PaidType { get; private set; }
	public bool HalfDay { get; private set; }
	public LeaveHalfDaySession? HalfDaySession { get; private set; }
	public DateTimeOffset StartDate { get; private set; }
	public DateTimeOffset EndDate { get; private set; }
	public DateOnly StartDateOnly { get; private set; }
	public DateOnly EndDateOnly { get; private set; }
	public EmployeeLeaveStatusType Status { get; private set; }
	public LeavePaidType? ApprovedPaidType { get; private set; }
	public decimal ApprovedLeaveUnits { get; private set; }
	public string? Description { get; private set; }
	public string? RejectionReason { get; private set; }
	public Employee? Employee { get; private set; }
	public LeavePolicy? LeavePolicy { get; private set; } // Navigation property
	public LeavePolicyRule? LeavePolicyRule { get; private set; }

	// Attachment
	public byte[]? Attachment { get; set; }

	private EmployeeLeave() { } // For ORM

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
		string description, string rejectionReason, LeaveHalfDaySession? halfDaySession = null) : base(id)
	{
		if (halfDaySession is { } session && (!halfDay || !Enum.IsDefined(session)))
			throw new BusinessException(HRErrorCodes.LeaveHalfDaySessionInvalid);
		if (halfDaySession.HasValue && startDate.Date != endDate.Date)
			throw new BusinessException(HRErrorCodes.LeaveHalfDayMustBeSingleDate);

		TenantId = tenantId;
		EmployeeId = Check.NotNull(employeeId, nameof(employeeId));
		LeavePolicyId = Check.NotNull(leavePolicyId, nameof(leavePolicyId));
		LeavePolicyRuleId = Check.NotNull(leavePolicyRuleId, nameof(leavePolicyRuleId));
		PaidType = paidType;
		HalfDay = halfDay;
		HalfDaySession = halfDaySession;
		StartDate = startDate;
		EndDate = endDate;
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

	/// <summary>
	/// Soft-cancel: transitions to Cancelled status with audit retention.
	/// Only allowed from Pending or Reviewed states unless the application workflow
	/// explicitly permits approved-leave cancellation.
	/// </summary>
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

	/// <summary>Factory method to create EmployeeLeave with proper initialization.</summary>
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
		LeaveHalfDaySession? halfDaySession = null)
	{
		return new EmployeeLeave(id, tenantId, employeeId, leavePolicyId, leavePolicyRuleId, paidType, halfDay,
			startDate, endDate, description, null!, halfDaySession);
	}
}
