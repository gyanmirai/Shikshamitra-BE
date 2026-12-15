using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Settings;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.Preferences;

[ApiController, Area("app"), RemoteService(Name = "Default"), Authorize, Route("api/me/preferences")]
public class ToastPreferencesController(IToastPreferencesAppService preferences) : AbpControllerBase
{
	[HttpGet]
	[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
	public Task<ToastPreferencesResponseDto> GetAsync() => preferences.GetAsync();

	[HttpPatch]
	public Task<ToastPreferencesResponseDto> UpdateAsync([FromBody] UpdateToastPreferencesDto input) =>
		preferences.UpdateAsync(input);
}
