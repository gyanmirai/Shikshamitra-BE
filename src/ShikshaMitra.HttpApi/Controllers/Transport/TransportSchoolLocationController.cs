using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Transport;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.Transport;

[ApiController]
[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_SchoolLocation.View)]
[Route("api/transport/settings/school-location")]
public class TransportSchoolLocationController(ITransportSchoolLocationAppService schoolLocation) : AbpController
{
	[HttpGet]
	public async Task<Result<TransportSchoolLocationDto>> GetAsync() =>
		Result.Success(await schoolLocation.GetAsync());

	[HttpPut]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_SchoolLocation.Add)]
	public async Task<Result<TransportSchoolPinDto>> SaveAsync([FromBody] TransportSchoolPinDto input) =>
		Result.Success(await schoolLocation.SaveAsync(input));
}
