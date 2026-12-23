using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Transport;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.Transport;

[ApiController]
[Authorize]
[Route("api/transport/seat-layouts")]
public class TransportSeatLayoutsController(ITransportSeatLayoutAppService service, ITransportAcademicScope academicScope) : AbpController
{
	[HttpGet]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_VehicleType.View)]
	public async Task<Result<List<TransportSeatLayoutDto>>> GetList(Guid academicYearId, Guid academicMediumId) =>
		Result.Success(await service.GetListAsync(await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId)));

	[HttpGet("options")]
	[Authorize(ShikshaMitraSubModulePermissions.VehicleManagement)]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.VehicleManagement.Add)]
	public async Task<Result<List<TransportSeatLayoutDto>>> GetOptions(Guid academicYearId, Guid academicMediumId, Guid vehicleTypeId) =>
		Result.Success(await service.GetOptionsAsync(await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), vehicleTypeId));

	[HttpPost]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_VehicleType.View)]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_VehicleType.Add)]
	public async Task<Result<TransportSeatLayoutDto>> Create(Guid academicYearId, Guid academicMediumId, SaveTransportSeatLayoutDto input) =>
		Result.Success(await service.CreateAsync(await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), input));

	[HttpPut("{id:guid}")]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_VehicleType.View)]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_VehicleType.Add)]
	public async Task<Result<TransportSeatLayoutDto>> Update(Guid id, Guid academicYearId, Guid academicMediumId, SaveTransportSeatLayoutDto input) =>
		Result.Success(await service.UpdateAsync(await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), id, input));
}
