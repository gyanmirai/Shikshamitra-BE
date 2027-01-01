using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;

namespace ShikshaMitra.Security.Authenticator;

public interface IAssistedRecoveryAppService : IApplicationService
{
	Task<RecoveryReviewDto> RequestAsync(RecoveryRequestInput input);
	Task<bool> DecideAsync(RecoveryDecisionInput input);
	Task<AuthenticatorSetupDto> BeginAsync(RecoveryOwnerInput input);
	Task<AuthenticatorConfirmationDto> ConfirmAsync(ConfirmAuthenticatorInput input);
}

public class RecoveryRequestInput
{
	public Guid UserId { get; set; }
	public Guid CaseId { get; set; }

	[Required, RegularExpression("^[0-9]{6}$"), DisableAuditing]
	public string TwoFactorCode { get; set; } = string.Empty;
}

public sealed class RecoveryDecisionInput : RecoveryRequestInput
{
	[Required, StringLength(4096), DisableAuditing]
	public string Ticket { get; set; } = string.Empty;
	[Required]
	public bool? Approve { get; set; }
}

public sealed class RecoveryReviewDto
{
	public string? Ticket { get; init; }
}

public sealed class RecoveryOwnerInput
{
	[Required, StringLength(4096), DisableAuditing]
	public string Ticket { get; set; } = string.Empty;

	[Required, StringLength(512), DisableAuditing]
	public string Password { get; set; } = string.Empty;
}
