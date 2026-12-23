using System;
using System.Text.Json;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportVehicleSeatLayout : AuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public Guid VehicleId { get; private set; }
	public Guid TemplateId { get; private set; }
	public Guid VehicleTypeId { get; private set; }
	public string TemplateName { get; private set; } = string.Empty;
	public int Version { get; private set; }
	public string DefinitionJson { get; private set; } = string.Empty;

	private TransportVehicleSeatLayout() { }

	public TransportVehicleSeatLayout(Guid id, Guid? tenantId, Guid academicYearId, Guid vehicleId, Guid templateId,
		Guid vehicleTypeId, string templateName, int version, TransportSeatLayoutDefinition definition) : base(id)
	{
		definition.Validate();
		TenantId = tenantId;
		AcademicYearId = academicYearId;
		VehicleId = vehicleId;
		TemplateId = templateId;
		VehicleTypeId = vehicleTypeId;
		TemplateName = templateName;
		Version = version;
		DefinitionJson = TransportSeatLayout.Serialize(definition);
	}

	public TransportSeatLayoutDefinition GetDefinition() => JsonSerializer.Deserialize<TransportSeatLayoutDefinition>(DefinitionJson)!;
}
