using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Transport;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.Transport;

[ApiController]
[Route("api/transport/routes/{routeId:guid}/legacy-migration")]
[Authorize(ShikshaMitraSubmodulePermissions.Transport.RouteManagement.MigrationReview)]
public class TransportLegacyRouteMigrationController(ITransportLegacyRouteMigrationAppService migration, ITransportAcademicScope academicScope) : AbpController
{
	[HttpGet]
	public async Task<Result<TransportLegacyRouteMigrationReportDto>> PreviewAsync([FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId, Guid routeId) =>
		Result.Success(await migration.PreviewAsync(await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), routeId));

	[HttpPost]
	public async Task<Result<TransportLegacyRouteMigrationReportDto>> ApplyAsync([FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId, Guid routeId) =>
		Result.Success(await migration.ApplyAsync(await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), routeId));

	[HttpPut("assignments/{assignmentId:guid}")]
	public async Task<IActionResult> ResolveAsync([FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId, Guid routeId, Guid assignmentId, ResolveTransportLegacyTripLinkDto input)
	{
		await migration.ResolveAsync(await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), routeId, assignmentId, input);
		return NoContent();
	}
}
