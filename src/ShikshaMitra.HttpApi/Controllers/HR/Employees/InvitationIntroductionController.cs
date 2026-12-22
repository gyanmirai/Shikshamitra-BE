using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HR.Employees.Onboarding;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.Employees;

[Area("app")]
[RemoteService(Name = "Default")]
[Route("api/hr/notifications/invitation-introduction")]
[Authorize]
public class InvitationIntroductionController(IInvitationIntroductionAppService service) : AbpControllerBase
{
	[HttpGet]
	public Task<InvitationIntroductionDto> GetAsync() => service.GetAsync();

	[HttpPut]
	public Task<InvitationIntroductionDto> SaveAsync([FromBody] InvitationIntroductionDto input) =>
		service.SaveAsync(input);
}
