using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollSubmissionEvidence
{
	// Only callers that already checked the actor against every member may supply batches here.
	// Display reads never supply the tracked snapshots that issuance must mutate.
	internal async Task<HashSet<Guid>> ReadStaleAsync(Guid tenantId, IEnumerable<PayrollSubmission> batches,
		IEnumerable<PayrollSubmissionEmployee> rows, Guid revision, List<PayrollReturnStaffDto>? roster)
	{
		using var runReads = runs.DisableTracking();
		using var previewReads = previewRows.DisableTracking();
		using var snapshotReads = snapshots.DisableTracking();
		using var reviewReads = reviews.DisableTracking();
		using var staffReads = employees.DisableTracking();
		using var bankReads = bankDetails.DisableTracking();
		var submitted = rows.ToLookup(x => x.SubmissionId);
		var stale = new HashSet<Guid>();
		foreach (var group in batches.GroupBy(x => (x.SourceRunId, x.Month, x.AcademicYearId)))
		{
			var (runId, month, academicYear) = group.Key;
			var eligible = new List<PayrollSubmission>();
			foreach (var batch in group)
			{
				var members = submitted[batch.Id];
				if (batch.TenantId != tenantId || batch.InputRevision != revision || batch.StaffCount == 0 ||
					members.Count() != batch.StaffCount || members.Any(x => x.TenantId != tenantId) ||
					members.Select(x => x.EmployeeId).Distinct().Count() != batch.StaffCount)
					stale.Add(batch.Id);
				else eligible.Add(batch);
			}
			if (eligible.Count == 0) continue;
			if (!await IsCurrentRunAsync(tenantId, runId, revision, month, academicYear))
			{
				stale.UnionWith(eligible.Select(x => x.Id));
				continue;
			}
			foreach (var window in Windows(eligible))
				await CheckWindowAsync(window.SelectMany(batch => submitted[batch.Id]), stale, tenantId, runId, revision, month, roster);
		}
		return stale;
	}

	private static IEnumerable<List<PayrollSubmission>> Windows(List<PayrollSubmission> batches)
	{
		// A single submission can contain 1,000 staff. Keep its withholding context together.
		var window = new List<PayrollSubmission>();
		var count = 0;
		foreach (var batch in batches)
		{
			if (count > 0 && count + batch.StaffCount > 1000)
			{
				yield return window;
				window = [];
				count = 0;
			}
			window.Add(batch);
			count += batch.StaffCount;
		}
		yield return window;
	}

	private async Task CheckWindowAsync(IEnumerable<PayrollSubmissionEmployee> rows, HashSet<Guid> stale,
		Guid tenantId, Guid runId, Guid revision, string month, List<PayrollReturnStaffDto>? roster)
	{
		var (year, monthNumber, _) = PayrollRunRules.ParseMonth(month);
		var members = rows.ToLookup(x => x.EmployeeId);
		var withholding = new Dictionary<Guid, (SalaryTdsRow Row, Employee Person)>();
		foreach (var chunk in members.Chunk(128))
		{
			var verified = await VerifyAsync(tenantId, runId, revision, month, chunk.Select(x => x.Key).ToArray());
			var current = verified.ToDictionary(x => x.Person.Id);
			foreach (var member in chunk)
			{
				foreach (var stored in member)
				{
					if (!current.TryGetValue(stored.EmployeeId, out var value) || !Matches(stored, value.Row))
						stale.Add(stored.SubmissionId);
					else if (roster != null)
					{
						var item = value.Row.Item;
						roster.Add(new(item.EmployeeId, item.EmployeeName, item.EmployeeIdentifier, null, null));
					}
				}
			}
			foreach (var row in SalaryTdsReviewer.PendingRows(verified.Select(x => x.Row.Item), year, monthNumber))
				withholding.Add(row.EmployeeId, (row, current[row.EmployeeId].Person));
		}

		// A previous employment can belong to another submitted row. Preserve the original
		// submission boundary for those chains and group ordinary independent rows together.
		var batches = members.SelectMany(x => x).Where(x => !stale.Contains(x.SubmissionId) && withholding.ContainsKey(x.EmployeeId))
			.GroupBy(x => x.SubmissionId).ToList();
		var groups = batches.GroupBy(batch => batch.Any(x => withholding[x.EmployeeId].Person.PreviousEmploymentId.HasValue)
			? batch.Key : (Guid?)null);
		foreach (var group in groups)
		{
			var submitted = group.SelectMany(batch => batch).ToList();
			var pending = submitted.Select(x => x.EmployeeId).Distinct().Select(id => withholding[id]).ToList();
			var blocked = await salaryTds.FindOpenIssuesAsync(pending.Select(x => x.Row).ToList(),
				pending.Select(x => x.Person).ToList(), year, monthNumber);
			stale.UnionWith(submitted.Where(row => blocked.ContainsKey(row.EmployeeId)).Select(x => x.SubmissionId));
		}
	}
}
