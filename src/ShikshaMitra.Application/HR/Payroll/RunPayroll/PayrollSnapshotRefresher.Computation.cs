using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollSnapshotRefresher
{
	private async Task<List<RunPayrollItem>> ComputeAsync(
		string internalMonthYear, int year, int month, Guid? academicYearId, List<Employee> scopedEmployees,
		bool preserveReviewedSnapshots, Func<int, Task>? reportProgress = null, Func<Task>? beforePersist = null,
		Guid? correctionEmployeeId = null, IReadOnlyCollection<EmployeeAttendance>? correctionAttendance = null,
		List<PayrollAdjustment>? correctionAdjustments = null, FrozenCorrectionCalculation? frozen = null, PayrollPreviewRun? publishingRun = null)
	{
		if (scopedEmployees.Count == 0)
		{
			return [];
		}

		var scopedIds = scopedEmployees.Select(x => x.Id).ToArray();
		var existingSlips = await salarySlipRepository.GetIssuedSummariesAsync(internalMonthYear, scopedIds);
		var finalizedEmployeeIds = existingSlips
			.Select(x => x.EmployeeId)
			.ToHashSet();
		var lockedIds = (await snapshotStore.GetLockedEmployeeIdsAsync(internalMonthYear, scopedIds)).ToHashSet();
		var originalCount = scopedEmployees.Count;
		scopedEmployees = scopedEmployees.Where(x => x.Id == correctionEmployeeId ||
			(!finalizedEmployeeIds.Contains(x.Id) && !lockedIds.Contains(x.Id))).ToList();
		var immutableCount = originalCount - scopedEmployees.Count;
		if (scopedEmployees.Count == 0) return [];
		var inputs = await LoadComputationInputsAsync(
			internalMonthYear, year, month, academicYearId, scopedEmployees, correctionEmployeeId, correctionAttendance, correctionAdjustments, frozen);

		var computedItems = new List<RunPayrollItem>();
		using var policyReadBatch = hrPolicyResolver.BeginReadBatch(scopedEmployees);
		using var pfReadBatch = providentFundComponentBuilder.BeginReadBatch();
		var calendarHolidays = new Dictionary<Guid, List<ShikshaMitra.HR.Calendar.Holidays.Holiday>>();
		var monthByPolicy = new Dictionary<(Guid Payroll, Guid Calendar), PayrollEmployeeComputationContext>();
		var loggedSetupIssues = new HashSet<string>();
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
				var calendarId = resolvedPolicies.PayrollWorkCalendarPolicy.Id;
				var key = (resolvedPolicies.PayrollPolicy.Id, calendarId);
				// Only the month basis and holidays are shared. Keep each person's own resolved assignment.
				if (!correctionEmployeeId.HasValue && monthByPolicy.TryGetValue(key, out var shared))
				{
					payrollContextByEmployee[employee.Id] = shared with { ResolvedPolicies = resolvedPolicies };
					continue;
				}
				var holidayOverrides = resolvedPolicies.PayrollPolicy.GetHolidayOverrides();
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
					(basis, workingUnitsByDate) = ResolveFrozenBasis(frozen.Basis, employee);
				else if (correctionEmployeeId.HasValue)
					basis = basis with { EmploymentEndDate = CorrectedLastDay(employee, PayrollRunRules.GetPayrollMonthEndDate(year, month)) };
				payrollContextByEmployee[employee.Id] = new PayrollEmployeeComputationContext(
					resolvedPolicies,
					workCalendarHolidays,
					workingUnitsByDate,
					basis,
					frozen?.HolidayImpact ?? PayrollRunItemBuilder.BuildHolidayImpactJson(year, month, workCalendarHolidays, holidayOverrides),
					payrollPolicyIssueCodes);
				if (!correctionEmployeeId.HasValue) monthByPolicy[key] = payrollContextByEmployee[employee.Id];
			}
			catch (BusinessException ex) when (PayrollRunRules.IsPayrollPolicySetupException(ex))
			{
				if (loggedSetupIssues.Add(ex.Code!))
					logger.LogWarning("Payroll preview setup issue in {Month}. ErrorCode={ErrorCode}", internalMonthYear, ex.Code);
				computedItems.Add(await BuildPayrollSetupIssueItemAsync(
					employee, inputs, year, month, correctionEmployeeId, finalizedEmployeeIds));
			}
		}

		var leaveUnitsByEmployee = correctionEmployeeId is Guid corrected
			? await ResolveCorrectionLeaveAsync(corrected, inputs.AttendanceByEmployee[corrected], scopedEmployees, year, month, payrollContextByEmployee, frozen)
			: await ResolveApprovedLeaveAsync(scopedEmployees, year, month, payrollContextByEmployee);
		var firstDay = new DateOnly(year, month, 1);
		var approvedCoverage = correctionEmployeeId.HasValue ? null : await attendanceBasisCapture.ReadApprovedAsync(
			payrollContextByEmployee.Keys.ToList(), firstDay, firstDay.AddMonths(1).AddDays(-1));
		var inputRevision = correctionEmployeeId.HasValue ? Guid.Empty : await inputRevisions.ReadMonthAsync(internalMonthYear);
		var attendanceEvidence = new Dictionary<Guid, PayrollBasisCaptureResult>();
		var adjustmentsByEmployee = await ResolveLateArrivalAdjustmentsAsync(
			internalMonthYear, year, month, scopedEmployees, inputs, payrollContextByEmployee, correctionEmployeeId, frozen);

		var period = new PfWagePeriod(new DateTime(year, month, 1));
		var priorMembers = period.IsTransition && !inputs.PfHandledExternally
			? await pfEligibilityResolver.GetMemberHistoryAsync(scopedEmployees.Select(x => x.Id).ToList(), period.Month, priorMonthsOnly: true)
			: null;
		using var attendanceBatch = attendanceBasisCapture.BeginBatch(scopedEmployees, firstDay);
		var lastProgress = Stopwatch.GetTimestamp();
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
			if (!inputs.PfHandledExternally && revision?.PfRuleId is not null &&
				inputs.ApplicationProfiles.GetValueOrDefault(employee.Id)?.ApplyPf != false &&
				(pfRule == null || pfRule.RequiresCeilingReview(year, month)))
				itemIssueCodes.Add(IssueCodes.PfRuleReviewRequired);
			if (revision == null)
			{
				itemIssueCodes.Add(IssueCodes.CompensationRevisionRequired);
			}
			if (approvedCoverage is not null)
			{
				var captured = await attendanceBatch.CaptureAsync(employee, internalMonthYear, inputRevision,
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
				frozen is null ? PayrollRunRules.GetEffectiveEmploymentStartDate(employee)
					: frozen.Basis.Days.Where(day => day.EmploymentEligible).Min(day => day.Date),
				ResolveShift(employee, inputs.ShiftsById),
				new PayrollStatutoryRuleSet(
					pfRule,
					revision == null ? [] : inputs.ProfessionalTaxSlabs.GetValueOrDefault(revision.StatutoryProfile) ?? [],
					EmployeeLifecycleEligibility.IsEmploymentCessationMonth(employee, year, month),
					inputs.EsiContexts.GetValueOrDefault(employee.Id), inputs.EsiConfigurationId)
				{
					StatutoryProfile = inputs.ApplicationProfiles.GetValueOrDefault(employee.Id),
					PfHandledExternally = inputs.PfHandledExternally,
					PfPeriod = pfRule == null ? null : period with
					{
						FirstEnrollment = priorMembers != null && !priorMembers.ContainsKey(employee.Id) &&
							PfEligibilityResolver.Declaration(revision).Membership == "NOT_MEMBER"
					}
				},
				revision, frozen?.Basis.MonthlyPolicy
			));
			// Each progress report owns a separate transaction and locks this school's input revision.
			if (reportProgress != null && computedItems.Count < scopedEmployees.Count &&
				Stopwatch.GetElapsedTime(lastProgress) >= TimeSpan.FromSeconds(1))
			{
				await reportProgress(computedItems.Count + immutableCount);
				lastProgress = Stopwatch.GetTimestamp();
			}
		}
		if (reportProgress != null) await reportProgress(computedItems.Count + immutableCount);

		await AddStatutoryAndSettlementEvidenceAsync(computedItems, inputs, internalMonthYear, year, month);
		if (!correctionEmployeeId.HasValue) await salaryTds.AddIssuesAsync(computedItems, scopedEmployees, year, month);
		if (beforePersist != null) await beforePersist();
		if (!correctionEmployeeId.HasValue)
			await snapshotStore.UpsertWithAttendanceBasisAsync(internalMonthYear, computedItems, preserveReviewedSnapshots,
				inputRevision, attendanceEvidence, publishingRun);
		return computedItems;
	}
}
