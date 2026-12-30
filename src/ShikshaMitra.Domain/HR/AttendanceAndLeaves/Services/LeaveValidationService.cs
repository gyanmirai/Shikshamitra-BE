using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class LeaveValidationService : DomainService
{
	private readonly IEmployeeLeaveRepository _employeeLeaveRepository;
	private readonly IEmployeeRepository _employeeRepository;
	private readonly IRepository<LeavePolicyRule, Guid> _leavePolicyRuleRepository;
	private readonly ILeavePolicyRepository _leavePolicyRepository;
	private readonly IAcademicYearRepository _academicYearRepository;
	private readonly LeaveReportingChainService _reportingChainService;
	private readonly LeaveWorkCalendarUnitService _leaveWorkCalendarUnitService;
	private readonly LeaveBalanceUnitService _leaveBalanceUnitService;
	private readonly HrPolicyResolver _hrPolicyResolver;
	private readonly LeaveCarryForwardBalanceReader _carryForwardBalanceReader;

	private readonly HrSchoolClock _schoolClock;

	public LeaveValidationService(
		HrSchoolClock schoolClock,
		IEmployeeLeaveRepository employeeLeaveRepository,
		IEmployeeRepository employeeRepository,
		IRepository<LeavePolicyRule, Guid> leavePolicyRuleRepository,
		ILeavePolicyRepository leavePolicyRepository,
		IAcademicYearRepository academicYearRepository,
		LeaveReportingChainService reportingChainService,
		LeaveWorkCalendarUnitService leaveWorkCalendarUnitService,
		LeaveBalanceUnitService leaveBalanceUnitService,
		HrPolicyResolver hrPolicyResolver,
		LeaveCarryForwardBalanceReader carryForwardBalanceReader)
	{
		_schoolClock = schoolClock;
		_employeeLeaveRepository = employeeLeaveRepository;
		_employeeRepository = employeeRepository;
		_leavePolicyRuleRepository = leavePolicyRuleRepository;
		_leavePolicyRepository = leavePolicyRepository;
		_academicYearRepository = academicYearRepository;
		_reportingChainService = reportingChainService;
		_leaveWorkCalendarUnitService = leaveWorkCalendarUnitService;
		_leaveBalanceUnitService = leaveBalanceUnitService;
		_hrPolicyResolver = hrPolicyResolver;
		_carryForwardBalanceReader = carryForwardBalanceReader;
	}

	public async Task EnsureActorMayChangeLeaveStatusAsync(
		Guid leaveRequesterEmployeeId,
		Guid actorEmployeeId,
		CancellationToken cancellationToken = default)
	{
		await _reportingChainService.EnsureActorMayChangeLeaveStatusAsync(
			leaveRequesterEmployeeId,
			actorEmployeeId,
			cancellationToken);
	}

	public static void EnsureWithinEmployment(Employee employee, DateOnly start, DateOnly end)
	{
		if (start < EmployeeLifecycleEligibility.GetEffectiveEmploymentStartDate(employee) ||
			!EmployeeLifecycleEligibility.IsAttendanceEligibleOnDate(employee.EmployeeStatusType,
				employee.StatusEffectiveDate, employee.StatusLastChangedAt, end))
			throw new BusinessException(HRErrorCodes.LeaveOutsideEmployment);
	}

	public async Task ValidateApprovalDatesAsync(EmployeeLeave leave)
	{
		var employee = await _employeeRepository.GetAsync(leave.EmployeeId);
		EnsureWithinEmployment(employee, leave.StartDateOnly, leave.EndDateOnly);
		await EnsureNoOverlapAsync(leave.EmployeeId, leave.StartDateOnly, leave.EndDateOnly, leave.Id);
	}

	private async Task EnsureNoOverlapAsync(Guid employeeId, DateOnly start, DateOnly end, Guid? excludeLeaveId)
	{
		if (await _employeeLeaveRepository.HasOverlappingLeaveAsync(employeeId, start, end, excludeLeaveId))
			throw new BusinessException(HRErrorCodes.LeaveOverlap);
	}

	public async Task<LeaveRequestPolicyResolution> ValidateLeaveRequestAsync(
		Guid employeeId,
		LeavePaidType paidType,
		DateTime startDate,
		DateTime endDate,
		bool halfDay = false,
		Guid? academicYearId = null,
		bool enforceEmployeeTimingRules = true,
		Guid? excludeLeaveId = null,
		bool hasAttachment = false)
	{
		if (startDate > endDate)
		{
			throw new BusinessException(HRErrorCodes.LeaveStartAfterEnd);
		}

		EnsureValidHalfDayRange(startDate, endDate, halfDay);

		var today = (await _schoolClock.ReadAsync()).LocalDate;
		if (enforceEmployeeTimingRules && startDate.Date < today)
		{
			throw new BusinessException(HRErrorCodes.LeavePastDate);
		}

		await EnsureNoOverlapAsync(employeeId, DateOnly.FromDateTime(startDate), DateOnly.FromDateTime(endDate), excludeLeaveId);

		var resolvedPolicies = await _hrPolicyResolver.ResolveAsync(employeeId, startDate, academicYearId);
		var leavePolicy = resolvedPolicies.LeavePolicy
			?? throw new BusinessException(HRErrorCodes.LeavePolicyNotFound);

		if (academicYearId.HasValue && leavePolicy.AcademicYearId != academicYearId.Value)
		{
			throw new BusinessException(HRErrorCodes.LeavePolicyNotFound);
		}

		if (!leavePolicy.IsActive || leavePolicy.Status != HrPolicyStatus.Active)
		{
			throw new BusinessException(HRErrorCodes.LeavePolicyInactive);
		}

		var rule = leavePolicy.FindActiveRule(paidType);
		if (rule == null)
		{
			throw new BusinessException(HRErrorCodes.LeavePolicyRuleNotFound);
		}

		var requestedUnits = await _leaveWorkCalendarUnitService.CalculateUnitsAsync(
			employeeId,
			startDate,
			endDate,
			halfDay,
			academicYearId);
		if (requestedUnits <= 0)
		{
			throw new BusinessException(HRErrorCodes.LeaveNoBusinessDaysInRange);
		}

		EnsureRuleAllowsRequest(rule, requestedUnits, halfDay, hasAttachment);
		await EnsureSufficientLeaveBalanceAsync(employeeId, leavePolicy, rule, requestedUnits, startDate);

		var daysDifference = (startDate.Date - today).Days;
		if (enforceEmployeeTimingRules && daysDifference < rule.MinNoticeDays)
		{
			throw new BusinessException(HRErrorCodes.LeaveNoticePeriod);
		}

		return new LeaveRequestPolicyResolution(leavePolicy, rule, requestedUnits);
	}

	private static void EnsureRuleAllowsRequest(
		LeavePolicyRule rule,
		decimal requestedUnits,
		bool halfDay,
		bool hasAttachment)
	{
		if (halfDay && !rule.AllowHalfDay)
		{
			throw new BusinessException(HRErrorCodes.LeaveHalfDayNotAllowed);
		}

		if (requestedUnits > rule.MaxDaysPerRequest)
		{
			throw new BusinessException(HRErrorCodes.LeaveMaxDaysExceeded);
		}

		if (rule.AttachmentRequiredAfterDays.HasValue &&
		    requestedUnits >= rule.AttachmentRequiredAfterDays.Value &&
		    !hasAttachment)
		{
			throw new BusinessException(HRErrorCodes.LeaveAttachmentRequired);
		}
	}

	private static void EnsureValidHalfDayRange(DateTime startDate, DateTime endDate, bool halfDay)
	{
		if (halfDay && startDate.Date != endDate.Date)
		{
			throw new BusinessException(HRErrorCodes.LeaveHalfDayMustBeSingleDate);
		}
	}
}
