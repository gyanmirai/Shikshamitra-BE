using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp;

namespace ShikshaMitra.HR.Audit;

[RemoteService(false)]
public class HrAuditTrailReader(IRepository<HrAuditEvent, Guid> repository, HrAuditTrailAccessService access)
	: ApplicationService, ITransientDependency
{
	public async Task<PagedResultDto<HrAuditEventDto>> GetListAsync(
		HrAuditEventListRequestDto input)
	{
		var query = await access.ApplyAsync(await repository.GetQueryableAsync(), input.EntityType);
		query = HrAuditTrailQuery.ApplyFilters(query, input);
		var total = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(HrAuditTrailQuery.ApplySorting(query, input.Sorting)
			.Skip(input.SkipCount)
			.Take(HrAuditTrailQuery.NormalizeMaxResultCount(input.MaxResultCount)));

		return new PagedResultDto<HrAuditEventDto>(total, rows.Select(HrAuditTrailProjection.ToDto).ToList());
	}
}
