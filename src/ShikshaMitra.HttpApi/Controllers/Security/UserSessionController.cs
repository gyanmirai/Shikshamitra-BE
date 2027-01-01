using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Security.Sessions;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Auditing;

namespace ShikshaMitra.Controllers.Security;

[Authorize, DisableAuditing, Area("app"), RemoteService(Name = "ShikshaMitra")]
[Route("api/security/me/sessions")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class UserSessionController(IUserSessionAppService sessions) : AbpControllerBase
{
	[HttpPost("revoke-all")]
	public async Task<IActionResult> RevokeAllAsync([FromBody] RevokeUserSessionsInput input)
	{
		if (!Request.Headers.Authorization.ToString().StartsWith("Bearer ", System.StringComparison.OrdinalIgnoreCase))
			return Unauthorized();
		if (!await sessions.RevokeAllAsync(input)) return BadRequest();
		return NoContent();
	}
}
