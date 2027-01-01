using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Security.Authenticator;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Auditing;
using Volo.Abp.Identity;

namespace ShikshaMitra.Controllers.Security;

[DisableAuditing, Area("app"), RemoteService(Name = "ShikshaMitra")]
[Route("api/security/assisted-recovery")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AssistedRecoveryController(IAssistedRecoveryAppService recovery) : AbpControllerBase
{
	[HttpPost("request"), Authorize(IdentityPermissions.Users.Update)]
	public Task<RecoveryReviewDto> RequestAsync([FromBody] RecoveryRequestInput input) =>
		recovery.RequestAsync(input);

	[HttpPost("decide"), Authorize(IdentityPermissions.Users.Update)]
	public Task<bool> DecideAsync([FromBody] RecoveryDecisionInput input) =>
		recovery.DecideAsync(input);

	[HttpPost("begin"), AllowAnonymous]
	public Task<AuthenticatorSetupDto> BeginAsync([FromBody] RecoveryOwnerInput input) =>
		recovery.BeginAsync(input);

	[HttpPost("confirm"), AllowAnonymous]
	public Task<AuthenticatorConfirmationDto> ConfirmAsync([FromBody] ConfirmAuthenticatorInput input) =>
		recovery.ConfirmAsync(input);
}
