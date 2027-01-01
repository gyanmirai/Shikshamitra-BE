using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;

namespace ShikshaMitra.Security.Authenticator;

public interface IAuthenticatorEnrollmentAppService : IApplicationService
{
	Task<AuthenticatorSetupDto> BeginAsync(BeginAuthenticatorInput input);
	Task<AuthenticatorConfirmationDto> ConfirmAsync(ConfirmAuthenticatorInput input);
}

public sealed class BeginAuthenticatorInput
{
	[StringLength(64), DisableAuditing]
	public string? RecoveryCode { get; set; }

	[Required, DisableAuditing]
	public string Password { get; set; } = string.Empty;
}

public sealed class ConfirmAuthenticatorInput
{
	[Required, StringLength(4096), DisableAuditing]
	public string Ticket { get; set; } = string.Empty;

	[Required, RegularExpression("^[0-9]{6}$"), DisableAuditing]
	public string Code { get; set; } = string.Empty;
}

public sealed class AuthenticatorSetupDto
{
	public bool AlreadyEnabled { get; init; }
	public string? SetupKey { get; init; }
	public string? Ticket { get; init; }
}

public sealed class AuthenticatorConfirmationDto
{
	public string[] RecoveryCodes { get; init; } = [];
}
