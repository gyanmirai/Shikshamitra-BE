using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Transport;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.Transport;

[ApiController]
[Area("app")]
[RemoteService(Name = "Default")]
[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_FeeConfiguration.View)]
[Route("api/transport/pricing-model")]
public class TransportPricingModelController(ITransportPricingModelAppService pricing) : AbpController
{
	private const string AddPermission = ShikshaMitraSubmodulePermissions.Transport.Settings_FeeConfiguration.Add;

	[HttpGet]
	public async Task<Result<TransportPricingModelStateDto>> Get([FromQuery] Guid academicYearId) =>
		Result.Success(await pricing.GetAsync(academicYearId));

	[HttpPost]
	[Authorize(AddPermission)]
	public async Task<Result<TransportPricingModelStateDto>> Lock([FromQuery] Guid academicYearId,
		[FromBody] LockTransportPricingModelDto input) => Result.Success(await pricing.LockAsync(academicYearId, input));

	[HttpPost("unlock")]
	[Authorize(AddPermission)]
	public async Task<Result<TransportPricingModelStateDto>> Unlock([FromQuery] Guid academicYearId,
		[FromBody] UnlockTransportPricingModelDto input) => Result.Success(await pricing.UnlockAsync(academicYearId, input));

	[HttpPost("rates")]
	[Authorize(AddPermission)]
	public async Task<Result<TransportPricingModelStateDto>> ScheduleRate([FromQuery] Guid academicYearId,
		[FromBody] ScheduleTransportPricingRateDto input) =>
		Result.Success(await pricing.ScheduleRateAsync(academicYearId, input));
}
