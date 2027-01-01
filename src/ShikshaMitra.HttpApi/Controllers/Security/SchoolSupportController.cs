using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HostTenants;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Auditing;

namespace ShikshaMitra.Controllers.Security;

[Authorize, DisableAuditing, Area("app"), RemoteService(Name = "ShikshaMitra")]
[Route("api/security/support-access")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class SchoolSupportController(ISchoolSupportAppService support) : AbpControllerBase
{
	[HttpPost("request"), Authorize(HostTenantConsts.SupportDiagnostics)]
	public Task<SupportRequestDto> RequestAsync([FromBody] SupportRequestInput input) => support.RequestAsync(input);

	[HttpPost("approve"), Authorize(HostTenantConsts.ManageSupport)]
	public Task<SupportGrantDto> ApproveAsync([FromBody] SupportApprovalInput input) => support.ApproveAsync(input);

	[HttpGet("school"), Authorize(HostTenantConsts.ManageSupport)]
	public Task<List<SupportGrantDto>> GetSchoolGrantsAsync() => support.GetSchoolGrantsAsync();

	[HttpGet("mine"), Authorize(HostTenantConsts.SupportDiagnostics)]
	public Task<List<SupportGrantDto>> GetMineAsync() => support.GetMineAsync();

	[HttpPost("{id:guid}/revoke"), Authorize(HostTenantConsts.ManageSupport)]
	public Task RevokeAsync(Guid id) => support.RevokeAsync(id);

	[HttpPost("{id:guid}/diagnostics"), Authorize(HostTenantConsts.SupportDiagnostics)]
	public Task<SupportDiagnosticsDto> ReadAsync(Guid id) => support.ReadAsync(id);
}
