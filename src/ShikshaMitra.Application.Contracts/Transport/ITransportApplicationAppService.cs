using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Transport;

public interface ITransportApplicationAppService
{
	Task<PagedResultDto<TransportApplicationDto>> GetListAsync(TransportApplicationListRequestDto input);
	Task<TransportApplicationDto> GetAsync(Guid applicationId, Guid academicYearId);
	Task<TransportApplicationDto> CreateAsync(Guid academicYearId, CreateUpdateTransportApplicationDto input);
	Task<TransportApplicationDto> UpdateAsync(Guid applicationId, Guid academicYearId, CreateUpdateTransportApplicationDto input);
	Task<List<TransportSuggestedRouteDto>> GetRouteOptionsAsync(TransportApplicationRouteOptionsRequestDto input);
	Task<List<TransportSuggestedRouteDto>> GetSuggestedRoutesAsync(Guid applicationId, Guid academicYearId);
	Task<TransportApplicationDto> AssignRouteStopAsync(Guid applicationId, Guid academicYearId, AssignTransportApplicationRouteStopDto input);
	Task<TransportApplicationDto> RetryFinanceAsync(Guid applicationId, Guid academicYearId);
	Task<TransportApplicationDto> ChangeStatusAsync(Guid applicationId, Guid academicYearId, ChangeTransportApplicationStatusDto input);
}
