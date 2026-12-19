using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ShikshaMitra.Transport;

public interface ITransportVehicleSettingsAppService
{
	Task<List<TransportVehicleTypeDto>> GetVehicleTypesAsync(Guid academicYearId);
	Task<TransportVehicleTypeDto> CreateVehicleTypeAsync(Guid academicYearId, CreateUpdateTransportVehicleTypeDto input);
	Task<TransportVehicleTypeDto> UpdateVehicleTypeAsync(Guid vehicleTypeId, Guid academicYearId, CreateUpdateTransportVehicleTypeDto input);
	Task DeleteVehicleTypeAsync(Guid vehicleTypeId, Guid academicYearId);

	Task<List<TransportRequiredVehicleDocumentDto>> GetRequiredVehicleDocumentsAsync(Guid academicYearId);
	Task<TransportRequiredVehicleDocumentDto> CreateRequiredVehicleDocumentAsync(Guid academicYearId, CreateUpdateTransportRequiredVehicleDocumentDto input);
	Task<TransportRequiredVehicleDocumentDto> UpdateRequiredVehicleDocumentAsync(Guid documentId, Guid academicYearId, CreateUpdateTransportRequiredVehicleDocumentDto input);
	Task DeleteRequiredVehicleDocumentAsync(Guid documentId, Guid academicYearId);

	Task<List<TransportServiceTypeDto>> GetServiceTypesAsync(Guid academicYearId);
	Task<TransportServiceTypeDto> CreateServiceTypeAsync(Guid academicYearId, CreateUpdateTransportServiceTypeDto input);
	Task<TransportServiceTypeDto> UpdateServiceTypeAsync(Guid serviceTypeId, Guid academicYearId, CreateUpdateTransportServiceTypeDto input);
	Task DeleteServiceTypeAsync(Guid serviceTypeId, Guid academicYearId);

	Task<List<TransportFuelTypeDto>> GetFuelTypesAsync(Guid academicYearId);
	Task<TransportFuelTypeDto> CreateFuelTypeAsync(Guid academicYearId, CreateUpdateTransportFuelTypeDto input);
	Task<TransportFuelTypeDto> UpdateFuelTypeAsync(Guid fuelTypeId, Guid academicYearId, CreateUpdateTransportFuelTypeDto input);
	Task DeleteFuelTypeAsync(Guid fuelTypeId, Guid academicYearId);

	Task<List<TransportOptionDto>> GetVehicleTypeOptionsAsync(Guid academicYearId);
	Task<List<TransportOptionDto>> GetFuelTypeOptionsAsync(Guid academicYearId);
	Task<List<TransportServiceTypeOptionDto>> GetServiceTypeOptionsAsync(Guid academicYearId);
}
