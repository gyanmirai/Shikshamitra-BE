using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Linq;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Persist the reviewed membership and exclusive staff claims together inside the submission transaction.</summary>
public class PayrollSubmissionBatchStore(
	PayrollApprovalAccess access,
	IRepository<PayrollSubmission, Guid> submissions,
	IRepository<PayrollSubmissionEmployee, Guid> submissionRows,
	IRepository<PayrollEmployeeClaim, Guid> claims,
	PayrollSubmissionEvidence evidence,
	IGuidGenerator guids,
	IClock clock,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal async Task<List<PayrollEmployeeClaim>> ReadClaimsAsync(string period, IReadOnlyCollection<Guid> ids) =>
		await queries.ToListAsync((await claims.GetQueryableAsync()).Where(x => x.Month == period && ids.Contains(x.EmployeeId)));

	internal async Task<Dictionary<Guid, PayrollEmployeeClaim>> ReadAvailableClaimsAsync(string period, IReadOnlyCollection<Guid> ids)
	{
		var staffClaims = (await ReadClaimsAsync(period, ids)).ToDictionary(x => x.EmployeeId);
		if (staffClaims.Values.Any(x => x.SubmissionId.HasValue))
			throw new BusinessException("PAYROLL_EMPLOYEE_ALREADY_SUBMITTED");
		return staffClaims;
	}

	internal async Task<PayrollSubmission> CreateBatchAsync(SubmitPayrollCommand command, string period, Guid? academicYear,
		Guid revision, int settingsVersion, List<PayrollVerifiedRow> ready, Dictionary<Guid, PayrollEmployeeClaim> staffClaims,
		Guid approver, Guid? stageId = null, Guid? roleId = null, Guid? cycleId = null, bool parent = false)
	{
		var batch = new PayrollSubmission(guids.Create(), access.TenantId, academicYear, period, command.PreviewRunId,
			revision, access.ActorId, approver, command.SelfFinalize, settingsVersion, command.PreviousSubmissionId,
			ready.Sum(x => x.Snapshot.NetPay), ready.Count, clock.Now, stageId, roleId);
		if (parent || cycleId.HasValue) batch.JoinCycle(cycleId ?? batch.Id);
		await submissions.InsertAsync(batch);
		foreach (var row in ready)
		{
			var id = row.Preview.EmployeeId;
			await submissionRows.InsertAsync(new PayrollSubmissionEmployee(guids.Create(), access.TenantId,
				batch.Id, id, row.Preview.Id, evidence.Seal(row), row.Snapshot.NetPay));
			if (staffClaims.TryGetValue(id, out var existing))
			{
				// Claims stay tracked for the full transaction, including newly inserted parent claims.
				existing.Claim(batch.Id);
			}
			else
			{
				var claim = new PayrollEmployeeClaim(guids.Create(), access.TenantId, period, id);
				claim.Claim(batch.Id);
				staffClaims.Add(id, claim);
				await claims.InsertAsync(claim);
			}
		}
		return batch;
	}

	internal async Task ReleaseAsync(PayrollSubmission batch, List<PayrollEmployeeClaim> activeClaims)
	{
		await submissions.UpdateAsync(batch);
		foreach (var claim in activeClaims)
		{
			claim.Release(batch.Id);
			await claims.UpdateAsync(claim);
		}
	}
}
