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
public class TransportLegacyRouteMigrationController(ITransportLegacyRouteMigrationAppService migration) : AbpController
{
	[HttpGet]
	public async Task<Result<TransportLegacyRouteMigrationReportDto>> PreviewAsync(Guid academicMediumId, Guid routeId) =>
		Result.Success(await migration.PreviewAsync(academicMediumId, routeId));

	[HttpPost]
	public async Task<Result<TransportLegacyRouteMigrationReportDto>> ApplyAsync(Guid academicMediumId, Guid routeId) =>
		Result.Success(await migration.ApplyAsync(academicMediumId, routeId));

	[HttpPut("assignments/{assignmentId:guid}")]
	public async Task<IActionResult> ResolveAsync(Guid academicMediumId, Guid routeId, Guid assignmentId, ResolveTransportLegacyTripLinkDto input)
	{
		await migration.ResolveAsync(academicMediumId, routeId, assignmentId, input);
		return NoContent();
	}
}
