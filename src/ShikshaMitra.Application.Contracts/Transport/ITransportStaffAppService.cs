using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Transport;

public interface ITransportStaffAppService
{
	Task<PagedResultDto<TransportStaffDto>> GetListAsync(TransportStaffListRequestDto input);
	Task<TransportStaffDto> GetAsync(Guid staffId, Guid academicYearId);
	Task<TransportStaffDto> CreateAsync(Guid academicYearId, CreateUpdateTransportStaffDto input);
	Task<TransportStaffDto> UpdateAsync(Guid staffId, Guid academicYearId, CreateUpdateTransportStaffDto input);
	Task<TransportStaffDto> ChangeStatusAsync(Guid staffId, Guid academicYearId, ChangeTransportStaffStatusDto input);
	Task<List<TransportOptionDto>> GetOptionsAsync(TransportStaffOptionsRequestDto input);
	Task<PagedResultDto<TransportOptionDto>> GetEmployeeOptionsAsync(TransportStaffEmployeeSearchDto input);
}
