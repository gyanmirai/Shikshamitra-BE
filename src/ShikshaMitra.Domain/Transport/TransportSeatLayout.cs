using System;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportSeatLayout : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public Guid VehicleTypeId { get; private set; }
	public string Name { get; private set; } = string.Empty;
	public string NormalizedName { get; private set; } = string.Empty;
	public string DefinitionJson { get; private set; } = string.Empty;
	public bool IsActive { get; private set; }

	private TransportSeatLayout() { }

	public TransportSeatLayout(Guid id, Guid? tenantId, Guid academicYearId, Guid vehicleTypeId,
		string name, TransportSeatLayoutDefinition definition, bool isActive) : base(id)
	{
		TenantId = tenantId;
		AcademicYearId = academicYearId;
		Update(vehicleTypeId, name, definition, isActive);
	}

	public void Update(Guid vehicleTypeId, string name, TransportSeatLayoutDefinition definition, bool isActive)
	{
		if (vehicleTypeId == Guid.Empty || string.IsNullOrWhiteSpace(name) || name.Trim().Length > 100 || definition == null)
			throw new BusinessException(TransportErrorCodes.SeatLayoutInvalid).WithData("Reason", "Enter a name, vehicle type and layout.");
		definition.Validate();
		VehicleTypeId = vehicleTypeId;
		Name = name.Trim();
		NormalizedName = NormalizeName(name);
		DefinitionJson = Serialize(definition);
		IsActive = isActive;
	}

	public TransportSeatLayoutDefinition GetDefinition() => JsonSerializer.Deserialize<TransportSeatLayoutDefinition>(DefinitionJson)!;

	public static string NormalizeName(string name) => name.Trim().ToUpperInvariant();

	internal static string Serialize(TransportSeatLayoutDefinition definition) =>
		JsonSerializer.Serialize(definition with { Overrides = [.. System.Linq.Enumerable.OrderBy(definition.Overrides, cell => (cell.Row, cell.Position))] });
}
