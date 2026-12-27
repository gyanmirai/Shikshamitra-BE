using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

// A review may follow an identical recalculation. An approval, submission or lock never follows it.
public class PayrollReviewContinuity(
	IDataProtectionProvider protection,
	IEmployeeRepository employees,
	IRepository<EmployeeAttendance, Guid> attendance,
	IEmployeePayrollDetailsRepository payrollDetails,
	IRepository<PayrollPreviewRun, Guid> runs,
	IRepository<PayrollRunReview, Guid> reviews,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	private const string Evidence = "PayrollReviewEvidence";
	private readonly IDataProtector protector = protection.CreateProtector("ShikshaMitra.PayrollReview.v1");

	internal async Task<Dictionary<Guid, string>> ReadEvidenceAsync(
		IReadOnlyDictionary<Guid, PayrollRunItemSnapshot> snapshots)
	{
		if (snapshots.Count == 0) return [];
		var ids = snapshots.Keys.ToArray();
		var (year, month, _) = PayrollRunRules.ParseMonth(snapshots.Values.First().MonthYear);
		var first = new DateOnly(year, month, 1);
		var last = first.AddMonths(1).AddDays(-1);
		// Status-only payroll has no frozen correction basis. Include the daily facts even when
		// a changed punch or absence happens to leave totals unchanged.
		var days = (await queries.ToListAsync((await attendance.GetQueryableAsync())
			.Where(x => Enumerable.Contains(ids, x.EmployeeId) && x.AttendanceDate >= first && x.AttendanceDate <= last)
			.OrderBy(x => x.EmployeeId).ThenBy(x => x.AttendanceDate).ThenBy(x => x.Id)
			.Select(x => new
			{
				x.EmployeeId, x.Id, x.AttendanceDate, x.StatusType, x.TimeIn, x.TimeOut, x.Source,
				ChangedAt = x.PayrollFactsChangedAt ?? x.LastModificationTime ?? x.CreationTime
			}))).ToLookup(x => x.EmployeeId);
		var staff = await queries.ToListAsync((await employees.GetQueryableAsync())
			.Where(x => Enumerable.Contains(ids, x.Id))
			.Select(x => new { x.Id, x.EmployeeCode, x.Department, x.Designation, x.DateOfJoining }));
		var accounts = await payrollDetails.GetByEmployeeIdsAsync(ids);
		return staff.ToDictionary(employee => employee.Id, employee =>
		{
			var row = snapshots[employee.Id];
			var account = accounts.GetValueOrDefault(employee.Id);
			var item = PayrollRunProjection.ToItem(row);
			item.ReviewStatus = ReviewStatuses.Pending;
			item.ReviewedByUserId = null;
			item.ReviewedAt = null;
			var basis = row.CorrectionBasisJson is null ? null :
				FrozenPayrollAttendanceBasis.Read(row.CorrectionBasisVersion, row.CorrectionBasisJson);
			return PayrollSubmissionEvidence.Fingerprint(new
			{
				row.TenantId, row.MonthYear, employee, item, Days = days[employee.Id], row.CorrectionBasisVersion,
				Basis = basis is null ? null : basis with { InputRevision = Guid.Empty },
				ZoneUnavailable = row.GetProperty<bool>(PayrollRunSnapshotStore.CurrentZoneUnavailableProperty),
				account?.BankName, account?.BranchName, account?.AccountHolderName, account?.AccountNumber, account?.IfscCode
			});
		});
	}

	internal void Capture(PayrollRunReview review, string digest) => review.SetProperty(Evidence, protector.Protect(digest));

	internal async Task ReconcileAsync(PayrollPreviewRun run, Dictionary<Guid, PayrollRunItemSnapshot> tracked,
		Dictionary<Guid, PayrollRunItemSnapshot> persisted)
	{
		if (persisted.Count == 0) return;
		var ids = persisted.Keys.ToArray();
		var marks = await queries.ToListAsync((await reviews.GetQueryableAsync()).Where(x =>
			x.MonthYear == run.Month && Enumerable.Contains(ids, x.EmployeeId)));
		foreach (var missing in ids.Except(marks.Select(x => x.EmployeeId)))
			tracked[missing].MarkPending();
		if (marks.Count == 0) return;
		var sourceIds = marks.Select(x => x.PreviewRunId.GetValueOrDefault()).Distinct().ToArray();
		var sources = await queries.ToListAsync((await runs.GetQueryableAsync()).Where(x =>
			Enumerable.Contains(sourceIds, x.Id) && x.TenantId == run.TenantId && x.Month == run.Month &&
			x.AcademicYearId == run.AcademicYearId && x.ScopeFingerprint == run.ScopeFingerprint && x.Status == "SUCCEEDED"));
		var validSources = sources.Where(x => x.HasCurrentCalculationVersion).Select(x => x.Id).ToHashSet();
		var evidence = await ReadEvidenceAsync(marks
			.Where(mark => mark.PreviewRunId is Guid id && validSources.Contains(id))
			.ToDictionary(mark => mark.EmployeeId, mark => persisted[mark.EmployeeId]));
		var invalid = new List<PayrollRunReview>();
		foreach (var review in marks)
		{
			var snapshot = persisted[review.EmployeeId];
			if (snapshot.ReviewedAt == review.ReviewedAt && snapshot.ReviewedByUserId == review.ReviewedByUserId &&
				evidence.TryGetValue(review.EmployeeId, out var digest) && Matches(review, digest))
			{
				review.Refresh(review.ReviewedByUserId, review.ReviewedAt, run.Id);
				continue;
			}
			tracked[review.EmployeeId].MarkPending();
			invalid.Add(review);
		}
		if (invalid.Count == 0) return;
		// Only explain a reset to the same authorized population and academic year.
		run.RecordReviewResets(invalid.Where(x => x.PreviewRunId is { } id && validSources.Contains(id))
			.Select(x => x.EmployeeId).ToArray());
		await reviews.DeleteManyAsync(invalid, autoSave: false);
	}

	private bool Matches(PayrollRunReview review, string digest)
	{
		if (review.GetProperty<string>(Evidence) is not { } saved) return false;
		try { return protector.Unprotect(saved) == digest; }
		catch (CryptographicException) { return false; }
	}
}
