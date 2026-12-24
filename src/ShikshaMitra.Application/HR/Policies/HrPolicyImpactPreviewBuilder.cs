using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
namespace ShikshaMitra.HR.Policies;
public partial class HrPolicyImpactPreviewBuilder(
	IRepository<HrPolicyAssignment, Guid> assignmentRepository,
	IRepository<WorkCalendarPolicy, Guid> workCalendarPolicyRepository,
	IRepository<PayrollPolicy, Guid> payrollPolicyRepository,
	IRepository<AttendancePolicy, Guid> attendancePolicyRepository,
	HrPolicyImpactConfirmationService confirmationService,
	HrPolicyArchiveFallbackWarningService archiveFallbackWarningService,
	HrPolicyWorkCalendarReferenceResolver workCalendarReferenceResolver,
	HrPolicyAffectedEmployeeResolver affectedEmployeeResolver,
	HrPolicyPayrollRiskReader payrollRiskReader,
	HrPolicyProposedRuleDifferenceReader ruleDifferences,
	IAsyncQueryableExecuter asyncExecuter, EmployeeShiftResolver shiftResolver)
	: ITransientDependency
{
	public async Task<HrPolicyImpactPreviewDto> BuildAsync(HrPolicyImpactPreviewRequestDto input)
	{
		var policyType = NormalizePolicyType(input.PolicyType);
		var academicYearId = input.AcademicYearId ?? await ResolveAcademicYearIdAsync(policyType, input.PolicyId, input);
		var preview = new HrPolicyImpactPreviewDto
		{
			PolicyType = policyType,
			PolicyId = input.PolicyId,
			AcademicYearId = academicYearId,
			Action = string.IsNullOrWhiteSpace(input.Action) ? "update" : input.Action.Trim().ToLowerInvariant()
		};

		await FillCurrentVersionAsync(preview);
		var changedMonths = await ruleDifferences.FillAsync(preview, input);
		preview.ProposedVersion = preview.CurrentVersion.HasValue ? preview.CurrentVersion.Value + 1 : 1;
		var isRestoreDraft = string.Equals(preview.Action, "restore-draft", StringComparison.OrdinalIgnoreCase);
		var includeDraftReferences = string.Equals(preview.Action, "archive", StringComparison.OrdinalIgnoreCase);
		var workCalendarRefs = isRestoreDraft
			? WorkCalendarPolicyReferences.Empty
			: await workCalendarReferenceResolver.ResolveAsync(policyType, input.PolicyId, academicYearId, includeDraftReferences);

		var affectedAssignments = isRestoreDraft
			? []
			: await GetAffectedAssignmentsAsync(policyType, input.PolicyId, academicYearId, workCalendarRefs);
		preview.AffectedAssignmentCount = affectedAssignments.Count;
		await archiveFallbackWarningService.AddAsync(preview, affectedAssignments);

		if (!isRestoreDraft)
		{
			var impact = await affectedEmployeeResolver.ResolveAsync(preview, input, workCalendarRefs);
			if (!impact.ChangesRules) preview.AffectedAssignmentCount = 0;
			if (impact.Sample.Count > 0)
			{
				var shifts = await shiftResolver.ForDateAsync(impact.Sample.Select(x => x.Id), await shiftResolver.TodayAsync());
				preview.AffectedEmployees = impact.Sample.Select(employee =>
					HrPolicyAssignmentProjection.MapAffectedEmployee(employee, shifts.GetValueOrDefault(employee.Id)?.Id)).ToList();
			}
			await payrollRiskReader.FillPayrollRiskAsync(preview, impact, workCalendarRefs, changedMonths);
			HrPolicyImpactWarningBuilder.AddLockedPayrollWarning(preview);
			// Initial coverage has no prior default to replace. Keep setup available without a token.
			if (!impact.InitialDefaultOnly) HrPolicyImpactWarningBuilder.AddAffectedEmployeeNotice(preview, warnWhenEmpty: false);
		}
		HrPolicyImpactWarningBuilder.AddWorkCalendarReferenceWarning(preview, workCalendarRefs);
		AddProposedWorkCalendarDeactivationWarning(preview, workCalendarRefs, input);
		await AddProposedWorkCalendarStatusWarningAsync(preview, input);
		if (isRestoreDraft)
		{
			preview.BlockingWarnings = HrPolicyImpactWarningBuilder.GetBlockingWarnings(preview);
			preview.RequiresConfirmation = false;
		}
		else
		{
			await confirmationService.AttachTokenAsync(preview);
		}
		HrPolicyImpactWarningBuilder.FinalizeSummary(preview);
		return preview;
	}

	public static string NormalizePolicyType(string value) => value.Trim().ToLowerInvariant().Replace("-", "_") switch
	{
		"workcalendar" or "work_calendar" => "work_calendar",
		"payroll" => "payroll",
		"attendance" => "attendance",
		_ => throw new BusinessException(HRErrorCodes.HrPolicyInvalidType)
	};

	private async Task<Guid> ResolveAcademicYearIdAsync(string policyType, Guid? policyId, HrPolicyImpactPreviewRequestDto input)
	{
		if (policyType == "work_calendar" && input.WorkCalendarPolicy?.AcademicYearId is Guid calendarYear && calendarYear != Guid.Empty)
		{
			return calendarYear;
		}
		if (policyType == "payroll" && input.PayrollPolicy?.AcademicYearId is Guid payrollYear && payrollYear != Guid.Empty)
		{
			return payrollYear;
		}
		if (policyType == "attendance" && input.AttendancePolicy?.AcademicYearId is Guid attendanceYear && attendanceYear != Guid.Empty)
		{
			return attendanceYear;
		}
		if (!policyId.HasValue)
		{
			throw new BusinessException(HRErrorCodes.HrPolicyAcademicYearRequiredForImpact);
		}

		return policyType switch
		{
			"work_calendar" => (await workCalendarPolicyRepository.GetAsync(policyId.Value)).AcademicYearId,
			"payroll" => (await payrollPolicyRepository.GetAsync(policyId.Value)).AcademicYearId,
			"attendance" => (await attendancePolicyRepository.GetAsync(policyId.Value)).AcademicYearId,
			_ => throw new BusinessException(HRErrorCodes.HrPolicyInvalidType)
		};
	}

	private async Task FillCurrentVersionAsync(HrPolicyImpactPreviewDto preview)
	{
		if (!preview.PolicyId.HasValue) { return; }

		var id = preview.PolicyId.Value;
		Guid year;
		switch (preview.PolicyType)
		{
			case "work_calendar":
				var calendar = await workCalendarPolicyRepository.GetAsync(id);
				(year, preview.CurrentVersion) = (calendar.AcademicYearId, calendar.Version);
				break;
			case "payroll":
				var payroll = await payrollPolicyRepository.GetAsync(id);
				(year, preview.CurrentVersion) = (payroll.AcademicYearId, payroll.Version);
				break;
			case "attendance":
				var attendance = await attendancePolicyRepository.GetAsync(id);
				(year, preview.CurrentVersion) = (attendance.AcademicYearId, attendance.Version);
				break;
			default:
				throw new BusinessException(HRErrorCodes.HrPolicyInvalidType);
		}
		if (year != preview.AcademicYearId) throw new BusinessException(HRErrorCodes.HrPolicyAssignmentAcademicYearMismatch);
	}

	private async Task<List<HrPolicyAssignment>> GetAffectedAssignmentsAsync(
		string policyType,
		Guid? policyId,
		Guid academicYearId,
		WorkCalendarPolicyReferences workCalendarRefs)
	{
		var query = (await assignmentRepository.GetQueryableAsync())
			.Where(x => x.AcademicYearId == academicYearId && x.IsActive);

		if (!policyId.HasValue) { return []; }

		query = policyType switch
		{
			"payroll" => query.Where(x => x.PayrollPolicyId == policyId.Value),
			"attendance" => query.Where(x => x.AttendancePolicyId == policyId.Value),
			"work_calendar" when workCalendarRefs.IsEmpty => query.Where(_ => false),
			"work_calendar" => query.Where(x =>
				workCalendarRefs.PayrollPolicyIds.Contains(x.PayrollPolicyId) ||
				workCalendarRefs.AttendancePolicyIds.Contains(x.AttendancePolicyId)),
			_ => query.Where(_ => false)
		};

		return await asyncExecuter.ToListAsync(query);
	}
}
