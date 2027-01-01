using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using Volo.Abp.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public class PayslipFinalizationGuard(IRepository<PayrollRunReview, Guid> reviews,
	IRepository<PayrollPreviewRun, Guid> runs, PayrollPreviewReviewGuard guard,
	PayrollSubmissionEvidence evidence, IPayrollInputRevisionStore revisions,
	IEmployeeAttendanceRepository attendance, IEmployeeLeaveRepository leaves, IAsyncQueryableExecuter queries,
	IRepository<PayrollRunItemSnapshot, Guid> snapshots, HrAttendanceTimeZoneStore timeZones) : ITransientDependency
{
	public async Task<PayrollRunItemSnapshot> RequireReviewedSnapshotAsync(SalarySlip slip, Guid finalizer)
	{
		if (slip.TenantId is not Guid tenantId) throw new BusinessException(HRErrorCodes.PayslipConflict);
		await ValidateAcceptedZoneKeysAsync(slip, tenantId);
		var reviewedBasis = await snapshots.FindAsync(item => item.TenantId == tenantId &&
			item.EmployeeId == slip.EmployeeId && item.MonthYear == slip.MonthYear);
		var requiresFallback = reviewedBasis?.GetProperty<bool>(PayrollRunSnapshotStore.CurrentZoneUnavailableProperty) == true ||
			reviewedBasis?.CorrectionBasisJson is not null &&
			FrozenPayrollAttendanceBasis.Read(reviewedBasis.CorrectionBasisVersion, reviewedBasis.CorrectionBasisJson) is { } frozen &&
			frozen.Days.Any(day => day.UsesCurrentZone);
		if (requiresFallback && (await timeZones.ReadAsync()).Zone is null)
			throw new BusinessException(HRErrorCodes.AttendanceTimeZoneUnavailable);
		var review = await reviews.FindAsync(x => x.EmployeeId == slip.EmployeeId && x.MonthYear == slip.MonthYear);
		if (review?.PreviewRunId == null) throw new BusinessException(HRErrorCodes.PayrollReviewRequiredBeforeLock);
		var run = await runs.GetAsync(review.PreviewRunId.Value);
		await guard.EnsureCurrentAsync(run.Id, slip.MonthYear, run.AcademicYearId, [slip.EmployeeId]);
		await guard.EnsureReviewedAsync(run.Id, [slip.EmployeeId], finalizer);
		var verified = await evidence.ReadCurrentAsync(tenantId, run.Id, await revisions.ReadMonthAsync(slip.MonthYear),
			slip.MonthYear, run.AcademicYearId, [slip.EmployeeId]);
		if (verified is not { Count: 1 }) throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
		var snapshot = verified[0].Snapshot;
		var byEmployee = new Dictionary<Guid, PayrollRunItemSnapshot> { [slip.EmployeeId] = snapshot };
		PayrollLockPreconditionGuard.EnsureReviewed([slip.EmployeeId], byEmployee, slip.MonthYear);
		PayrollLockPreconditionGuard.EnsureNoBlockingSetupIssues([slip.EmployeeId], byEmployee, slip.MonthYear);
		return snapshot;
	}

	private async Task ValidateAcceptedZoneKeysAsync(SalarySlip slip, Guid tenantId)
	{
		var first = DateOnly.ParseExact(slip.MonthYear + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
		var last = first.AddMonths(1).AddDays(-1);
		var attendanceQuery = await attendance.GetQueryableAsync();
		var rows = await queries.ToListAsync(attendanceQuery.Where(row => row.TenantId == tenantId &&
			row.EmployeeId == slip.EmployeeId && row.AttendanceDate >= first && row.AttendanceDate <= last));
		var leaveQuery = await leaves.GetQueryableAsync();
		var approvals = (await queries.ToListAsync(leaveQuery.Where(leave => leave.TenantId == tenantId &&
			leave.EmployeeId == slip.EmployeeId && leave.Status == EmployeeLeaveStatusType.Approved &&
			leave.StartDateOnly <= last && leave.EndDateOnly >= first))).Where(leave => leave.HasShiftRelativeEvidence).ToList();
		var pinned = rows.Where(AttendancePunchEditProtection.HasAcceptedAttendanceEvidence).ToList();
		if (pinned.Any(row => HrAttendanceTimeZoneStore.TryResolve(row.AcceptedSchoolTimeZoneId) is null) ||
			approvals.Any(leave => HrAttendanceTimeZoneStore.TryResolve(leave.ApprovedSchoolTimeZoneId) is null))
			throw new BusinessException(HRErrorCodes.AttendanceTimeZoneUnavailable);
		if (pinned.Any(row => approvals.Any(leave => leave.StartDateOnly <= row.AttendanceDate && leave.EndDateOnly >= row.AttendanceDate &&
			!string.Equals(row.AcceptedSchoolTimeZoneId, leave.ApprovedSchoolTimeZoneId, StringComparison.Ordinal))))
			throw new BusinessException(HRErrorCodes.AttendanceTimeZoneConflict);
	}
}
