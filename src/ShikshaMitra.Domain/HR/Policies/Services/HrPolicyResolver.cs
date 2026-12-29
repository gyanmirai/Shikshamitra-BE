using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;
namespace ShikshaMitra.HR.Policies;

public sealed record HrResolvedPolicies(
	Guid EmployeeId,
	Guid AcademicYearId,
	DateTime Date,
	HrPolicyAssignment? Assignment,
	string PolicySource,
	WorkCalendarPolicy PayrollWorkCalendarPolicy,
	WorkCalendarPolicy AttendanceWorkCalendarPolicy,
	PayrollPolicy PayrollPolicy,
	AttendancePolicy AttendancePolicy,
	LeavePolicy? LeavePolicy,
	IReadOnlyList<HrPolicyResolutionStep> ResolutionSteps);

public sealed record HrPolicyResolutionStep(
	string Source,
	HrPolicyAssignmentTargetType? TargetType,
	string? TargetKey,
	string? TargetDisplayName,
	Guid? AssignmentId,
	int? Priority,
	string Status,
	string SkipReason,
	Guid? PayrollPolicyId,
	Guid? AttendancePolicyId,
	Guid? LeavePolicyId);

public partial class HrPolicyResolver(
	IRepository<Employee, Guid> employeeRepository,
	IRepository<AcademicYear, Guid> academicYearRepository,
	IRepository<PayrollPolicy, Guid> payrollPolicyRepository,
	IRepository<AttendancePolicy, Guid> attendancePolicyRepository,
	ILeavePolicyRepository leavePolicyRepository,
	IRepository<WorkCalendarPolicy, Guid> workCalendarPolicyRepository,
	HrPolicyAssignmentResolver assignmentResolver)
	: DomainService
{
	private Dictionary<string, object?>? readBatch;
	public IDisposable BeginReadBatch(IEnumerable<IEmployeeGroupCandidate> employees, bool restrictAssignmentsToPage = false)
	{
		var previous = readBatch;
		var page = restrictAssignmentsToPage ? employees.ToArray() : null;
		readBatch = (page ?? employees).ToDictionary(x => $"employee:{x.Id}", x => (object?) x);
		var assignments = assignmentResolver.BeginReadBatch(pageEmployees: page);
		return new Volo.Abp.DisposeAction(() => { readBatch = previous; assignments.Dispose(); });
	}
	private async Task<T> ReadAsync<T>(string key, Func<Task<T>> load)
	{
		if (readBatch?.TryGetValue(key, out var cached) == true)
		{
			if (cached is ExceptionDispatchInfo missing) missing.Throw();
			return (T) cached!;
		}
		try
		{
			var result = await load();
			if (readBatch != null) readBatch[key] = result;
			return result;
		}
		catch (Exception exception) when (readBatch != null && exception is BusinessException or EntityNotFoundException)
		{
			// Everyone in the batch shares a missing policy, so look for it once and not once per person.
			readBatch[key] = ExceptionDispatchInfo.Capture(exception);
			throw;
		}
	}
	public async Task<HrResolvedPolicies> ResolveAsync(
		Guid employeeId,
		DateTime date,
		Guid? academicYearId = null,
		CancellationToken cancellationToken = default,
		HrPolicyAssignment? proposedAssignment = null,
		Guid? replacedAssignmentId = null,
		bool includeSteps = true)
	{
		var targetDate = date.Date;
		var attendancePage = !includeSteps && proposedAssignment == null && replacedAssignmentId == null &&
			assignmentResolver.IsPageEmployee(employeeId);
		var resolvedAcademicYearId = academicYearId ?? await ReadAsync($"date:{targetDate.Ticks}",
			() => ResolveAcademicYearIdAsync(targetDate, attendancePage, cancellationToken));
		var employee = await ReadAsync<IEmployeeGroupCandidate>($"employee:{employeeId}",
			async () => await employeeRepository.GetAsync(employeeId, cancellationToken: cancellationToken));
		var resolution = await assignmentResolver.ResolveForEmployeeAsync(employee, resolvedAcademicYearId,
			targetDate, cancellationToken, proposedAssignment, replacedAssignmentId, includeSteps);
		return await LoadPoliciesAsync(employeeId, targetDate, resolvedAcademicYearId, resolution, attendancePage, cancellationToken);
	}

	internal IDisposable BeginHolidayReadBatch()
	{
		// Attendance owns the employee and assignment batch, including its disposal.
		var previous = readBatch;
		readBatch = [];
		return new DisposeAction(() => readBatch = previous);
	}

	// A register batch has already ranked dated assignments. Re-evaluate the winner at payroll
	// month end, then apply the same default, leave and calendar validation as a standalone read.
	internal async Task<HrResolvedPolicies> ResolveHolidayAsync(
		HrAttendanceWorkCalendarResolver calendars, Guid employeeId, DateTime monthEnd)
	{
		var (year, resolution) = await calendars.ResolveAssignmentAsync(employeeId, monthEnd);
		return await LoadPoliciesAsync(employeeId, monthEnd, year, resolution, true, default);
	}

	private async Task<HrResolvedPolicies> LoadPoliciesAsync(Guid employeeId, DateTime targetDate,
		Guid resolvedAcademicYearId, HrPolicyAssignmentResolution resolution, bool attendancePage,
		CancellationToken cancellationToken)
	{
		var assignment = resolution.Assignment;
		if (attendancePage && assignment == null)
			await LoadPageDefaultsAsync(resolvedAcademicYearId, cancellationToken);
		var payrollPolicy = assignment is null
			? await ReadAsync($"default-payroll:{resolvedAcademicYearId}", () => ResolveDefaultPayrollPolicyAsync(resolvedAcademicYearId, cancellationToken))
			: await ReadAsync($"payroll:{assignment.PayrollPolicyId}", () => payrollPolicyRepository.GetAsync(assignment.PayrollPolicyId, cancellationToken: cancellationToken));
		var attendancePolicy = assignment is null
			? await ReadAsync($"default-attendance:{resolvedAcademicYearId}", () => ResolveDefaultAttendancePolicyAsync(resolvedAcademicYearId, cancellationToken))
			: await ReadAsync($"attendance:{assignment.AttendancePolicyId}", () => attendancePolicyRepository.GetAsync(assignment.AttendancePolicyId, cancellationToken: cancellationToken));
		var leavePolicy = assignment?.LeavePolicyId is Guid leavePolicyId
			? await ReadAsync($"leave:{leavePolicyId}", () => leavePolicyRepository.GetWithRulesAsync(leavePolicyId, cancellationToken))
			: await ReadAsync($"default-leave:{resolvedAcademicYearId}", () => ResolveDefaultLeavePolicyAsync(resolvedAcademicYearId, cancellationToken));

		EnsurePolicyUsable(payrollPolicy.AcademicYearId, payrollPolicy.Status, resolvedAcademicYearId, HRErrorCodes.DefaultPayrollPolicyRequired);
		EnsurePolicyUsable(attendancePolicy.AcademicYearId, attendancePolicy.Status, resolvedAcademicYearId, HRErrorCodes.DefaultAttendancePolicyRequired);
		EnsureLeavePolicyUsable(leavePolicy, resolvedAcademicYearId);
		var payrollWorkCalendar = await ReadAsync($"calendar:{payrollPolicy.WorkCalendarPolicyId}", () => workCalendarPolicyRepository.GetAsync(payrollPolicy.WorkCalendarPolicyId, cancellationToken: cancellationToken));
		var attendanceWorkCalendar = await ReadAsync($"calendar:{attendancePolicy.WorkCalendarPolicyId}", () => workCalendarPolicyRepository.GetAsync(attendancePolicy.WorkCalendarPolicyId, cancellationToken: cancellationToken));
		EnsureWorkCalendarUsable(payrollWorkCalendar.AcademicYearId, payrollWorkCalendar.Status, resolvedAcademicYearId);
		EnsureWorkCalendarUsable(attendanceWorkCalendar.AcademicYearId, attendanceWorkCalendar.Status, resolvedAcademicYearId);

		return new HrResolvedPolicies(employeeId, resolvedAcademicYearId, targetDate, assignment,
			assignment is null ? "default" : assignment.TargetType.ToString().ToLowerInvariant(),
			payrollWorkCalendar, attendanceWorkCalendar, payrollPolicy, attendancePolicy, leavePolicy, resolution.Steps);
	}

	public async Task<HrResolvedPolicies> ResolvePreviewAsync(
		Guid? employeeId,
		Guid? groupId,
		DateTime date,
		Guid academicYearId,
		CancellationToken cancellationToken = default,
		HrPolicyAssignment? proposedAssignment = null,
		Guid? replacedAssignmentId = null)
	{
		var targetDate = date.Date;
		if (employeeId.HasValue)
		{
			return await ResolveAsync(employeeId.Value, targetDate, academicYearId, cancellationToken, proposedAssignment, replacedAssignmentId);
		}

		var resolution = await assignmentResolver.ResolvePreviewAsync(groupId, academicYearId, targetDate, cancellationToken, proposedAssignment, replacedAssignmentId);
		var assignment = resolution.Assignment;
		var payrollPolicy = assignment is null
			? await ResolveDefaultPayrollPolicyAsync(academicYearId, cancellationToken)
			: await payrollPolicyRepository.GetAsync(assignment.PayrollPolicyId, cancellationToken: cancellationToken);
		var attendancePolicy = assignment is null
			? await ResolveDefaultAttendancePolicyAsync(academicYearId, cancellationToken)
			: await attendancePolicyRepository.GetAsync(assignment.AttendancePolicyId, cancellationToken: cancellationToken);
		var leavePolicy = assignment?.LeavePolicyId is Guid leavePolicyId
			? await leavePolicyRepository.GetWithRulesAsync(leavePolicyId, cancellationToken)
			: await ResolveDefaultLeavePolicyAsync(academicYearId, cancellationToken);

		EnsurePolicyUsable(payrollPolicy.AcademicYearId, payrollPolicy.Status, academicYearId, HRErrorCodes.DefaultPayrollPolicyRequired);
		EnsurePolicyUsable(attendancePolicy.AcademicYearId, attendancePolicy.Status, academicYearId, HRErrorCodes.DefaultAttendancePolicyRequired);
		EnsureLeavePolicyUsable(leavePolicy, academicYearId);
		var payrollWorkCalendar = await workCalendarPolicyRepository.GetAsync(payrollPolicy.WorkCalendarPolicyId, cancellationToken: cancellationToken);
		var attendanceWorkCalendar = await workCalendarPolicyRepository.GetAsync(attendancePolicy.WorkCalendarPolicyId, cancellationToken: cancellationToken);
		EnsureWorkCalendarUsable(payrollWorkCalendar.AcademicYearId, payrollWorkCalendar.Status, academicYearId);
		EnsureWorkCalendarUsable(attendanceWorkCalendar.AcademicYearId, attendanceWorkCalendar.Status, academicYearId);

		return new HrResolvedPolicies(
			employeeId ?? Guid.Empty,
			academicYearId,
			targetDate,
			assignment,
			assignment is null ? "default" : assignment.TargetType.ToString(),
			payrollWorkCalendar,
			attendanceWorkCalendar,
			payrollPolicy,
			attendancePolicy,
			leavePolicy,
			resolution.Steps);
	}
}
