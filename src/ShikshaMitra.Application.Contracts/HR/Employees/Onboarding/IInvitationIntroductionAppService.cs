using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Employees.Onboarding;

public interface IInvitationIntroductionAppService : IApplicationService
{
	Task<InvitationIntroductionDto> GetAsync();
	Task<InvitationIntroductionDto> SaveAsync(InvitationIntroductionDto input);
}

public class InvitationIntroductionDto
{
	// Plain text only. The invitation service always owns the action link and expiry.
	[Required(AllowEmptyStrings = true)]
	[StringLength(400)]
	[RegularExpression(@"^(?!.*[\p{L}\d]\.[\p{L}\d])[^<>@:/\\\p{Cc}\p{Cf}]*$")]
	public string Introduction { get; set; } = string.Empty;
}
