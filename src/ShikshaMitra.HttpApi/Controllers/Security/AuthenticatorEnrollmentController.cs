using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Security.Authenticator;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Auditing;

namespace ShikshaMitra.Controllers.Security;

[Authorize, DisableAuditing, Area("app"), RemoteService(Name = "ShikshaMitra")]
[Route("api/security/me/authenticator")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AuthenticatorEnrollmentController(IAuthenticatorEnrollmentAppService enrollment) : AbpControllerBase
{
	[HttpPost("begin")]
	public Task<AuthenticatorSetupDto> BeginAsync([FromBody] BeginAuthenticatorInput input) =>
		enrollment.BeginAsync(input);

	[HttpPost("confirm")]
	public Task<AuthenticatorConfirmationDto> ConfirmAsync([FromBody] ConfirmAuthenticatorInput input) =>
		enrollment.ConfirmAsync(input);
}
