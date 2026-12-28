using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Policies;

public class HrPolicyEmployeeOverrideReader(
	IRepository<HrPolicyAssignment, Guid> assignmentRepository,
	IAsyncQueryableExecuter asyncExecuter)
	: ITransientDependency
{
	public async Task<List<HrPolicyAssignment>> FindActiveAsync(
		Guid yearId, string targetKey, DateTime start, DateTime? end, Guid? excludeId = null)
	{
		var query = await assignmentRepository.GetQueryableAsync();
		var last = end?.Date ?? DateTime.MaxValue.Date;
		var first = start.Date;
		return await asyncExecuter.ToListAsync(query.Where(x =>
			x.AcademicYearId == yearId &&
			x.TargetType == HrPolicyAssignmentTargetType.Employee &&
			x.TargetKey == targetKey && x.IsActive && x.Id != excludeId &&
			x.EffectiveFrom <= last &&
			(!x.EffectiveTo.HasValue || x.EffectiveTo.Value >= first)));
	}
}
