using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Transport;

public interface ITransportStopAppService
{
	Task<PagedResultDto<TransportStopDto>> GetListAsync(TransportStopListRequestDto input);
	Task<List<string>> GetZoneOptionsAsync(Guid academicYearId);
	Task<TransportStopSchoolOriginDto?> GetSchoolOriginAsync(Guid academicYearId);
	Task<TransportStopPricingContextDto> GetPricingContextAsync(Guid academicYearId, Guid? stopId);
	Task<TransportStopDto> CreateAsync(Guid academicYearId, CreateUpdateTransportStopDto input);
	Task<TransportStopDto> UpdateAsync(Guid stopId, Guid academicYearId, CreateUpdateTransportStopDto input);
	Task<TransportStopDto> ChangeStatusAsync(Guid stopId, Guid academicYearId, ChangeTransportStatusDto input);
}
