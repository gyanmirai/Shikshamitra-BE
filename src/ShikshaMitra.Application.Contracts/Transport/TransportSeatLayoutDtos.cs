using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Transport;

public interface ITransportSeatLayoutAppService : IApplicationService
{
	Task<List<TransportSeatLayoutDto>> GetListAsync(Guid yearId);
	Task<List<TransportSeatLayoutDto>> GetOptionsAsync(Guid yearId, Guid vehicleTypeId);
	Task<TransportSeatLayoutDto> CreateAsync(Guid yearId, SaveTransportSeatLayoutDto input);
	Task<TransportSeatLayoutDto> UpdateAsync(Guid yearId, Guid id, SaveTransportSeatLayoutDto input);
}

public sealed class SaveTransportSeatLayoutDto
{
	[Required, MaxLength(100)]
	public string Name { get; set; } = string.Empty;
	public Guid VehicleTypeId { get; set; }
	[Required]
	public TransportSeatLayoutDefinition Definition { get; set; } = null!;
	public bool IsActive { get; set; } = true;
	public string? ConcurrencyStamp { get; set; }
}

public sealed record TransportSeatLayoutDto(Guid Id, string Name, Guid VehicleTypeId, string VehicleTypeName,
	TransportSeatLayoutDefinition Definition, bool IsActive, string ConcurrencyStamp);

public sealed record VehicleSeatLayoutDto(Guid Id, Guid TemplateId, string TemplateName, Guid VehicleTypeId,
	int Version, TransportSeatLayoutDefinition Definition);

public sealed class VehicleSeatLayoutSelectionDto
{
	public Guid TemplateId { get; set; }
	public string? TemplateConcurrencyStamp { get; set; }
	public int? ExpectedVersion { get; set; }
	[Required]
	public TransportSeatLayoutDefinition Definition { get; set; } = null!;
}
