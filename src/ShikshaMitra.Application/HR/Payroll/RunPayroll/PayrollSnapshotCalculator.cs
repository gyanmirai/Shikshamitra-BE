using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Calculates editable preview rows or a correction proposal. Snapshot publication is separate.</summary>
public class PayrollSnapshotCalculator(
	PayrollSnapshotInputsReader reader,
	PayrollSnapshotBasisResolver basisResolver,
	PayrollSnapshotAttendanceAdjustments attendanceAdjustments,
	PayrollAttendanceBasisCapture attendanceBasisCapture,
	IPayrollInputRevisionStore inputRevisions,
	PfEligibilityResolver pfEligibilityResolver,
	PayrollSnapshotRowBuilder rows,
	PayrollSnapshotEvidence evidence) : ITransientDependency
{
	internal async Task<PayrollSnapshotCalculation> CalculateAsync(
		string internalMonthYear, int year, int month, Guid? academicYearId, List<Employee> employees,
		PayrollCorrectionInputs? correction = null, Func<int, Task>? reportProgress = null, int immutableCount = 0)
	{
		var inputs = await reader.ReadAsync(internalMonthYear, year, month, academicYearId, employees, correction);
		var contexts = await basisResolver.ResolveAsync(
			internalMonthYear, year, month, inputs.Calendar.AcademicYearId, employees, correction);
		var items = new List<RunPayrollItem>(employees.Count);
		using var pfReadBatch = rows.BeginReadBatch();
		foreach (var employee in employees.Where(x => !contexts.ContainsKey(x.Id)))
			items.Add(await rows.BuildAsync(employee, inputs, year, month, correction, context: null,
				inputs.AdjustmentsByEmployee.GetValueOrDefault(employee.Id) ?? []));

		var leave = await attendanceAdjustments.ResolveLeaveAsync(employees, year, month, inputs, contexts, correction);
		var firstDay = new DateOnly(year, month, 1);
		var approvedCoverage = correction is not null ? null : await attendanceBasisCapture.ReadApprovedAsync(
			contexts.Keys.ToList(), firstDay, firstDay.AddMonths(1).AddDays(-1));
		var inputRevision = correction is not null ? Guid.Empty : await inputRevisions.ReadMonthAsync(internalMonthYear);
		var attendanceEvidence = new Dictionary<Guid, PayrollBasisCaptureResult>();
		var adjustments = await attendanceAdjustments.ResolveLateArrivalAdjustmentsAsync(
			internalMonthYear, year, month, employees, inputs, contexts, correction);
		var period = new PfWagePeriod(new DateTime(year, month, 1));
		var priorMembers = period.IsTransition && !inputs.Compensation.PfHandledExternally
			? await pfEligibilityResolver.GetMemberHistoryAsync(employees.Select(x => x.Id).ToList(), period.Month, priorMonthsOnly: true)
			: null;

		using var attendanceBatch = attendanceBasisCapture.BeginBatch(employees, firstDay);
		var lastProgress = Stopwatch.GetTimestamp();
		foreach (var employee in employees)
		{
			if (!contexts.TryGetValue(employee.Id, out var context)) continue;
			var employeeLeave = leave.GetValueOrDefault(employee.Id);
			var coverageReviewRequired = false;
			if (approvedCoverage is not null)
			{
				var captured = await attendanceBatch.CaptureAsync(employee, internalMonthYear, inputRevision,
					inputs.AttendanceByEmployee.GetValueOrDefault(employee.Id) ?? [], approvedCoverage[employee.Id],
					inputs.ShiftsById.GetValueOrDefault(employee.Id), context.Basis, context.ResolvedPolicies.AttendancePolicy,
					employeeLeave);
				attendanceEvidence[employee.Id] = captured;
				coverageReviewRequired = captured.RequiresCoverageReview;
			}

			items.Add(await rows.BuildAsync(employee, inputs, year, month, correction, context,
				adjustments.GetValueOrDefault(employee.Id) ?? [], employeeLeave, coverageReviewRequired, period,
				firstEnrollmentCandidate: priorMembers != null && !priorMembers.ContainsKey(employee.Id)));
			// Progress locks the school revision in its own transaction. Throttle updates and always send the final count.
			if (reportProgress != null && items.Count < employees.Count && Stopwatch.GetElapsedTime(lastProgress) >= TimeSpan.FromSeconds(1))
			{
				await reportProgress(items.Count + immutableCount);
				lastProgress = Stopwatch.GetTimestamp();
			}
		}
		if (reportProgress != null) await reportProgress(items.Count + immutableCount);

		await evidence.ApplyAsync(items, inputs.Compensation, internalMonthYear, year, month);
		return new PayrollSnapshotCalculation(items, inputRevision, attendanceEvidence);
	}
}

internal sealed record PayrollSnapshotCalculation(
	List<RunPayrollItem> Items, Guid InputRevision, Dictionary<Guid, PayrollBasisCaptureResult> AttendanceEvidence);
