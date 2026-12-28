using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Transport;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.Transport;

[ApiController]
[Authorize]
public class TransportSettingsDeletionReviewController(ITransportVehicleSettingsAppService settings,
	ITransportBillingAppService billing, ITransportAcademicScope academicScope) : AbpController
{
	[HttpGet("api/transport/settings/deletion-review/{kind}/{id}")]
	public async Task<Result<TransportSettingsDeletionReviewDto>> Get(string kind, Guid id,
		[FromQuery] Guid? academicYearId, [FromQuery] Guid academicMediumId = default)
	{
		var year = await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId);
		// The owning application service checks the exact setting's view and delete permissions and year scope.
		var review = kind == "zone-area"
			? await billing.ReviewZoneAreaDeletionAsync(id, year)
			: await settings.ReviewDeletionAsync(kind, id, year);
		return Result.Success(review);
	}
}
