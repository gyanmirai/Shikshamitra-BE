using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Appraisal;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class AppraisalAppService
{
	public async Task<AppraisalResultDto> AddAssignmentsAsync(Guid id, AppraisalAssignmentsInput input)
	{
		var actor = await access.GetActorAsync();
		actor.Require(Permissions.Manage);
		var cycle = await cycles.FindAsync(c => c.TenantId == actor.TenantId && c.Id == id)
			?? throw new AbpAuthorizationException();
		var levels = await RequireManagedCycleAsync(actor, id, cycle.AcademicYearId);
		var rows = await BuildReviewsAsync(actor, cycle, levels, input.Assignments);
		var ids = rows.Select(r => r.EmployeeId).ToArray();
		if (await reviews.AnyAsync(r => r.TenantId == actor.TenantId && r.CycleId == id && Enumerable.Contains(ids, r.EmployeeId)))
			throw new BusinessException(AppraisalErrors.Conflict);
		try
		{
			// Flush here so competing batches hit the unique tenant, cycle and employee key inside this transaction.
			await reviews.InsertManyAsync(rows, autoSave: true);
		}
		catch (Exception ex) when (ex.GetBaseException() is DbException { SqlState: "23505" })
		{
			throw new BusinessException(AppraisalErrors.Conflict, innerException: ex);
		}
		return new(id);
	}

	private async Task<int> RequireManagedCycleAsync(AppraisalActor actor, Guid cycleId, Guid yearId)
	{
		// Only a scoped independent manager may extend a cycle. Its approval count was fixed at launch.
		var visible = await VisibleAsync(actor, yearId, includeHistory: true);
		return await AsyncExecuter.FirstOrDefaultAsync(visible.Where(x => x.IsManager && x.Cycle.Id == cycleId)
			.Select(x => (int?)x.Review.ApprovalLevels)) ?? throw new AbpAuthorizationException();
	}

	private async Task<List<StaffAppraisal>> BuildReviewsAsync(AppraisalActor actor, AppraisalCycle cycle,
		int levels, AppraisalAssignmentInput[] assignments)
	{
		if (assignments is not { Length: >= 1 and <= 100 } ||
			assignments.Any(a => a is null || a.Contributors is { Length: > 8 } || a.Contributors?.Any(c => c is null) == true) ||
			assignments.Select(a => a.EmployeeId).Distinct().Count() != assignments.Length)
			throw new BusinessException(AppraisalErrors.InvalidInput);
		var pairs = assignments.Concat(assignments.SelectMany(a => (a.Contributors ?? [])
			.Select(c => new AppraisalAssignmentInput(a.EmployeeId, c.EmployeeId)))).ToArray();
		var users = await access.RequirePairsAsync(actor, cycle.AcademicYearId, pairs);
		var now = UtcNow;
		return assignments.Select(a => new StaffAppraisal(GuidGenerator.Create(), cycle, a.EmployeeId,
			a.ReviewerId, users[a.EmployeeId], users[a.ReviewerId], actor.UserId, now, levels,
			a.Contributors?.Select(c => new AppraisalInvitation(c.EmployeeId, users[c.EmployeeId], c.Relationship)).ToArray())).ToList();
	}
}
