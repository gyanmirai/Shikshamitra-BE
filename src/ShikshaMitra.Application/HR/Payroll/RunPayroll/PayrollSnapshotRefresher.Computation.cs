using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Services;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollSnapshotRefresher
{
	private async Task<List<RunPayrollItem>> ComputeAsync(
		string internalMonthYear, int year, int month, Guid? academicYearId, List<Employee> scopedEmployees,
		bool preserveReviewedSnapshots, Func<int, Task>? reportProgress = null, Func<Task>? beforePersist = null,
		Guid? correctionEmployeeId = null, IReadOnlyCollection<EmployeeAttendance>? correctionAttendance = null,
		FrozenCorrectionCalculation? frozen = null)
	{
		if (scopedEmployees.Count == 0)
		{
			return [];
		}

		var existingSlips = await salarySlipRepository.GetByMonthAsync(internalMonthYear);
		var finalizedEmployeeIds = existingSlips
			.Where(x => x.Status is SalarySlipStatus.Finalized or SalarySlipStatus.Paid)
			.Select(x => x.EmployeeId)
			.ToHashSet();
		var lockedIds = (await snapshotStore.GetByMonthAsync(internalMonthYear)).Where(x => x.IsLocked)
			.Select(x => x.EmployeeId).ToHashSet();
		var originalCount = scopedEmployees.Count;
		scopedEmployees = scopedEmployees.Where(x => x.Id == correctionEmployeeId ||
			(!finalizedEmployeeIds.Contains(x.Id) && !lockedIds.Contains(x.Id))).ToList();
		var immutableCount = originalCount - scopedEmployees.Count;
		if (scopedEmployees.Count == 0) return [];
		var inputs = await LoadComputationInputsAsync(
			internalMonthYear, year, month, academicYearId, scopedEmployees, correctionEmployeeId, correctionAttendance, frozen);

		var computedItems = new List<RunPayrollItem>();
		using var policyReadBatch = hrPolicyResolver.BeginReadBatch(scopedEmployees);
		using var pfReadBatch = providentFundComponentBuilder.BeginReadBatch();
		var calendarHolidays = new Dictionary<Guid, List<ShikshaMitra.HR.Calendar.Holidays.Holiday>>();
		var payrollContextByEmployee = new Dictionary<Guid, PayrollEmployeeComputationContext>();
		var policyResolutionDate = PayrollRunRules.GetPayrollPolicyResolutionDate(year, month);
		foreach (var employee in scopedEmployees)
		{
			try
			{
				var resolvedPolicies = await hrPolicyResolver.ResolveAsync(
					employee.Id,
					policyResolutionDate,
					inputs.Calendar.AcademicYearId);
				var holidayOverrides = resolvedPolicies.PayrollPolicy.GetHolidayOverrides();
				var calendarId = resolvedPolicies.PayrollWorkCalendarPolicy.Id;
				if (!calendarHolidays.TryGetValue(calendarId, out var workCalendarHolidays))
				{
					workCalendarHolidays = await basisPreviewResolver.GetIncludedWorkCalendarHolidaysAsync(calendarId, year, month);
					calendarHolidays[calendarId] = workCalendarHolidays;
				}
				var workingUnitsByDate = PayrollMonthCalendar.BuildWorkingUnitsByDate(
					year,
					month,
					workCalendarHolidays,
					resolvedPolicies.PayrollPolicy.SaturdayWorkPolicy,
					holidayOverrides,
					resolvedPolicies.PayrollWorkCalendarPolicy);
				var payrollPolicyIssueCodes = new List<string>();
				var basis = basisPreviewResolver.Resolve(
					resolvedPolicies.PayrollPolicy,
					year,
					month,
					workingUnitsByDate,
					payrollPolicyIssueCodes);
				if (frozen is not null)
				{
					workingUnitsByDate = frozen.Basis.Days.ToDictionary(day => day.Date, day => day.MaximumPayableUnits);
					basis = new PayrollBasisDaysResult(frozen.Basis.BasisDays, frozen.Basis.DayCalculationMode,
						frozen.Basis.UsedDefaultDayCalculation, WorkingUnitsByDate: workingUnitsByDate);
				}
				payrollContextByEmployee[employee.Id] = new PayrollEmployeeComputationContext(
					resolvedPolicies,
					workCalendarHolidays,
					workingUnitsByDate,
					basis,
					frozen?.HolidayImpact ?? PayrollRunItemBuilder.BuildHolidayImpactJson(year, month, workCalendarHolidays, holidayOverrides),
					payrollPolicyIssueCodes);
			}
			catch (BusinessException ex) when (PayrollRunRules.IsPayrollPolicySetupException(ex))
			{
				logger.LogWarning(
					ex,
					"Payroll preview setup issue for staff {EmployeeId} in {Month}. ErrorCode={ErrorCode}",
					employee.Id,
					internalMonthYear,
					ex.Code);
				var payrollDetails = inputs.PayrollDetailsByEmployee.GetValueOrDefault(employee.Id);
				var payrollComponents = await GetPayrollComponentsAsync(
					inputs.CompensationByEmployee, employee.Id, year, month, inputs.PfHandledExternally);
				var revision = inputs.CompensationByEmployee.GetValueOrDefault(employee.Id)?.Revision;
				var pfRule = await providentFundComponentBuilder.ResolveRuleAsync(
					inputs.PfHandledExternally ? null : revision?.PfRuleId,
					employee.Id,
					year,
					month);
				computedItems.Add(PayrollRunItemBuilder.BuildPayrollSetupIssueItem(
					employee,
					inputs.AttendanceByEmployee.GetValueOrDefault(employee.Id) ?? new List<EmployeeAttendance>(),
					payrollDetails,
					payrollComponents,
					inputs.AdjustmentsByEmployee.GetValueOrDefault(employee.Id) ?? new List<PayrollAdjustment>(),
					year,
					month,
					!correctionEmployeeId.HasValue && finalizedEmployeeIds.Contains(employee.Id),
					correctionEmployeeId.HasValue ? null : inputs.ReviewByEmployee.GetValueOrDefault(employee.Id),
					inputs.PreviousMonthNetPayByEmployee.GetValueOrDefault(employee.Id),
					leaveUnitsByDate: null,
					revision == null
						? new[] { IssueCodes.PayrollPolicyConfiguration, IssueCodes.CompensationRevisionRequired }
						: new[] { IssueCodes.PayrollPolicyConfiguration },
					PayrollRunRules.GetEffectiveEmploymentStartDate(employee),
					new PayrollStatutoryRuleSet(
						pfRule,
						inputs.ProfessionalTaxSlabs,
						EmployeeLifecycleEligibility.IsEmploymentCessationMonth(employee, year, month),
						inputs.EsiContexts.GetValueOrDefault(employee.Id), inputs.EsiConfigurationId)
					{ StatutoryProfile = inputs.ApplicationProfiles.GetValueOrDefault(employee.Id), PfHandledExternally = inputs.PfHandledExternally },
					revision));
			}
		}

		var leaveUnitsByEmployee = frozen is null ? await ResolveApprovedLeaveAsync(scopedEmployees, year, month, payrollContextByEmployee) : new()
		{
			[frozen.Basis.EmployeeId] = frozen.Basis.Days.Where(day => day.EmploymentEligible && day.LeaveUnits is not null)
				.ToDictionary(day => day.Date, day => day.LeaveUnits!)
		};
		var firstDay = new DateOnly(year, month, 1);
		var approvedCoverage = correctionEmployeeId.HasValue ? null : await attendanceBasisCapture.ReadApprovedAsync(
			payrollContextByEmployee.Keys.ToList(), firstDay, firstDay.AddMonths(1).AddDays(-1));
		var inputRevision = correctionEmployeeId.HasValue ? Guid.Empty : await inputRevisions.ReadAsync();
		var attendanceEvidence = new Dictionary<Guid, PayrollBasisCaptureResult>();
		var adjustmentsByEmployee = await ResolveLateArrivalAdjustmentsAsync(
			internalMonthYear, year, month, scopedEmployees, inputs, payrollContextByEmployee, correctionEmployeeId, frozen);

		foreach (var employee in scopedEmployees)
		{
			if (!payrollContextByEmployee.TryGetValue(employee.Id, out var payrollContext))
			{
				continue;
			}

			var payrollDetails = inputs.PayrollDetailsByEmployee.GetValueOrDefault(employee.Id);
			var payrollComponents = await GetPayrollComponentsAsync(
				inputs.CompensationByEmployee, employee.Id, year, month, inputs.PfHandledExternally);
			var revision = inputs.CompensationByEmployee.GetValueOrDefault(employee.Id)?.Revision;
			var pfRule = await providentFundComponentBuilder.ResolveRuleAsync(
				inputs.PfHandledExternally ? null : revision?.PfRuleId,
				employee.Id,
				year,
				month);
			var itemIssueCodes = payrollContext.PayrollPolicyIssueCodes.ToList();
			if (revision == null)
			{
				itemIssueCodes.Add(IssueCodes.CompensationRevisionRequired);
			}
			if (approvedCoverage is not null)
			{
				var captured = await attendanceBasisCapture.CaptureAsync(employee, internalMonthYear, firstDay, inputRevision,
					inputs.AttendanceByEmployee.GetValueOrDefault(employee.Id) ?? [], approvedCoverage[employee.Id],
					ResolveShift(employee, inputs.ShiftsById), payrollContext.Basis, payrollContext.ResolvedPolicies.AttendancePolicy,
					leaveUnitsByEmployee.GetValueOrDefault(employee.Id));
				attendanceEvidence[employee.Id] = captured;
				if (captured.RequiresCoverageReview) itemIssueCodes.Add(IssueCodes.AttendanceCoverageReviewRequired);
			}
			computedItems.Add(PayrollRunItemBuilder.BuildPayrollItem(
				employee,
				inputs.AttendanceByEmployee.GetValueOrDefault(employee.Id) ?? new List<EmployeeAttendance>(),
				payrollDetails,
				payrollComponents,
				adjustmentsByEmployee.GetValueOrDefault(employee.Id) ?? new List<PayrollAdjustment>(),
				payrollContext.Basis,
				year,
				month,
				payrollContext.WorkCalendarHolidays,
				leaveUnitsByEmployee.GetValueOrDefault(employee.Id),
				payrollContext.ResolvedPolicies,
				payrollContext.HolidayImpactJson,
				!correctionEmployeeId.HasValue && finalizedEmployeeIds.Contains(employee.Id),
				correctionEmployeeId.HasValue ? null : inputs.ReviewByEmployee.GetValueOrDefault(employee.Id),
				inputs.PreviousMonthNetPayByEmployee.GetValueOrDefault(employee.Id),
				itemIssueCodes,
				frozen is null ? PayrollRunRules.GetEffectiveEmploymentStartDate(employee) : firstDay,
				ResolveShift(employee, inputs.ShiftsById),
				new PayrollStatutoryRuleSet(
					pfRule,
					inputs.ProfessionalTaxSlabs,
					EmployeeLifecycleEligibility.IsEmploymentCessationMonth(employee, year, month),
					inputs.EsiContexts.GetValueOrDefault(employee.Id), inputs.EsiConfigurationId)
				{ StatutoryProfile = inputs.ApplicationProfiles.GetValueOrDefault(employee.Id), PfHandledExternally = inputs.PfHandledExternally },
				revision, frozen?.Basis.MonthlyPolicy
			));
			if (reportProgress != null && (computedItems.Count % 25 == 0 || computedItems.Count == scopedEmployees.Count))
				await reportProgress(computedItems.Count + immutableCount);
		}

		await AddStatutoryAndSettlementEvidenceAsync(computedItems, inputs, internalMonthYear, year, month);
		if (beforePersist != null) await beforePersist();
		if (!correctionEmployeeId.HasValue)
			await snapshotStore.UpsertWithAttendanceBasisAsync(internalMonthYear, computedItems, preserveReviewedSnapshots,
				inputRevision, attendanceEvidence);
		return computedItems;
	}
}
