using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Transport;

public interface ITransportRouteAppService
{
	Task<PagedResultDto<TransportRouteDto>> GetListAsync(TransportRouteListRequestDto input);
	Task<TransportRouteDto> GetAsync(Guid routeId, Guid academicYearId);
	Task<TransportRouteDto> CreateAsync(Guid academicYearId, CreateUpdateTransportRouteDto input);
	Task<TransportRouteDto> UpdateAsync(Guid routeId, Guid academicYearId, CreateUpdateTransportRouteDto input);
	Task<List<TransportRouteStopDto>> GetStopsAsync(Guid routeId, Guid academicYearId);
	Task<List<TransportRouteStopDto>> AssignStopsAsync(Guid routeId, Guid academicYearId, AssignTransportRouteStopsDto input);
	Task<TransportRouteStopDistanceDto?> GetPricingDistanceAsync(Guid routeId, Guid academicYearId, Guid stopId);
	Task<TransportRouteStopDistanceDto> SavePricingDistanceAsync(Guid routeId, Guid academicYearId,
		Guid stopId, TransportRouteStopDistanceInputDto input);
	Task<TransportRouteDto> ChangeStatusAsync(Guid routeId, Guid academicYearId, ChangeTransportStatusDto input);
	Task<TransportRouteAssignmentDto?> GetVehicleAssignmentAsync(Guid routeId, Guid academicYearId);
	Task<TransportRouteAssignmentDto> AssignVehicleAsync(Guid routeId, Guid academicYearId, AssignTransportRouteVehicleDto input);
	Task DeleteVehicleAssignmentAsync(Guid routeId, Guid academicYearId);
	Task<PagedResultDto<TransportVehicleHistoryRowDto>> GetVehicleHistoryAsync(Guid routeId, TransportVehicleMaintenanceListRequestDto input);
	Task<PagedResultDto<TransportVehicleHistoryRowDto>> GetDriverConductorHistoryAsync(Guid routeId, TransportVehicleMaintenanceListRequestDto input);
}
