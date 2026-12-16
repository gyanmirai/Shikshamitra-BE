using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Audit;

[RemoteService(false)]
[Authorize]
public class HrAuditTrailAppService(
	HrAuditTrailReader reader)
	: ApplicationService, IHrAuditTrailAppService
{
	public async Task<PagedResultDto<HrAuditEventDto>> GetListAsync(HrAuditEventListRequestDto input)
	{
		return await reader.GetListAsync(input);
	}

	public async Task<PagedResultDto<HrAuditEventDto>> GetEntityEventsAsync(string entityType, Guid entityId, HrAuditEventListRequestDto input)
	{
		input.EntityType = entityType;
		input.EntityId = entityId;
		return await GetListAsync(input);
	}
}
