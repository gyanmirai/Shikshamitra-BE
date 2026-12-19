using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Transport;

public interface ITransportVehicleAppService
{
	Task<PagedResultDto<TransportVehicleDto>> GetListAsync(TransportVehicleListRequestDto input);
	Task<TransportVehicleDto> GetAsync(Guid vehicleId, Guid academicYearId);
	Task<TransportVehicleDto> CreateAsync(Guid academicYearId, RegisterTransportVehicleDto input);
	Task<PagedResultDto<TransportProviderDto>> GetProvidersAsync(TransportProviderListRequestDto input);
	Task<TransportVehicleDto> UpdateAsync(Guid vehicleId, Guid academicYearId, CreateUpdateTransportVehicleDto input);
	Task<TransportVehicleDto> ChangeStatusAsync(Guid vehicleId, Guid academicYearId, ChangeTransportVehicleStatusDto input);
	Task<List<TransportVehicleOptionDto>> GetOptionsAsync(TransportVehicleOptionsRequestDto input);

	Task<List<TransportVehicleDocumentDto>> GetDocumentsAsync(Guid vehicleId, Guid academicYearId);
	Task<TransportVehicleDocumentDto> UploadDocumentAsync(Guid vehicleId, Guid academicYearId, TransportVehicleDocumentUploadDto input);
	Task<TransportVehicleDocumentDto> UpdateDocumentAsync(Guid vehicleId, Guid documentId, Guid academicYearId, TransportVehicleDocumentUploadDto input);
	Task<TransportVehicleDocumentDownloadDto> DownloadDocumentAsync(Guid vehicleId, Guid documentId, Guid academicYearId);
	Task DeleteDocumentAsync(Guid vehicleId, Guid documentId, Guid academicYearId);

	Task<TransportVehicleComplianceDto> SaveComplianceAsync(Guid vehicleId, Guid academicYearId, TransportVehicleComplianceDto input);
	Task<PagedResultDto<TransportVehicleMaintenanceRecordDto>> GetMaintenanceRecordsAsync(Guid vehicleId, TransportVehicleMaintenanceListRequestDto input);
	Task<TransportVehicleMaintenanceRecordDto> AddMaintenanceRecordAsync(Guid vehicleId, Guid academicYearId, CreateTransportVehicleMaintenanceRecordDto input);
	Task<PagedResultDto<TransportVehicleHistoryRowDto>> GetRouteHistoryAsync(Guid vehicleId, TransportVehicleMaintenanceListRequestDto input);
	Task<PagedResultDto<TransportVehicleHistoryRowDto>> GetDriverHistoryAsync(Guid vehicleId, TransportVehicleMaintenanceListRequestDto input);
}
