using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Linq;

namespace ShikshaMitra.Transport;

// Called inside the existing vehicle write transaction and transport dependency lock.
public class TransportVehicleSeatLayoutWriter(
	IRepository<TransportVehicleSeatLayout, Guid> versions,
	IReadOnlyRepository<TransportSeatLayout, Guid> templates,
	IReadOnlyRepository<TransportSeatAllocation, Guid> allocations,
	TransportPricingModelReader schoolDate,
	IAsyncQueryableExecuter executor,
	IGuidGenerator guids) : ITransientDependency
{
	public async Task<TransportVehicleSeatLayout?> PrepareAsync(Guid vehicleId, Guid? tenantId, Guid yearId,
		Guid vehicleTypeId, int seatingCapacity, VehicleSeatLayoutSelectionDto? selection)
	{
		var query = await versions.GetQueryableAsync();
		var current = await executor.FirstOrDefaultAsync(query.Where(row => row.TenantId == tenantId &&
			row.AcademicYearId == yearId && row.VehicleId == vehicleId).OrderByDescending(row => row.Version));
		if (selection == null)
		{
			if (current != null)
				ValidateVehicle(vehicleTypeId, seatingCapacity, current.VehicleTypeId, current.GetDefinition());
			return null;
		}

		if (selection.ExpectedVersion != current?.Version)
			throw new AbpDbConcurrencyException();
		if (selection.Definition == null)
			throw new BusinessException(TransportErrorCodes.SeatLayoutInvalid);
		selection.Definition.Validate();
		var template = await templates.FindAsync(selection.TemplateId);
		var usingSavedTemplate = current != null && current.TemplateId == selection.TemplateId &&
			selection.TemplateConcurrencyStamp == null;
		if (!usingSavedTemplate && (template == null || !template.IsActive ||
			template.TenantId != tenantId || template.AcademicYearId != yearId ||
			template.VehicleTypeId != vehicleTypeId))
			throw new BusinessException(TransportErrorCodes.SeatLayoutUnavailable);
		if (!usingSavedTemplate && selection.TemplateConcurrencyStamp != template!.ConcurrencyStamp)
			throw new AbpDbConcurrencyException();
		var typeId = usingSavedTemplate ? current!.VehicleTypeId : template!.VehicleTypeId;
		ValidateVehicle(vehicleTypeId, seatingCapacity, typeId, selection.Definition);
		var next = new TransportVehicleSeatLayout(guids.Create(), tenantId, yearId, vehicleId,
			selection.TemplateId, typeId, usingSavedTemplate ? current!.TemplateName : template!.Name,
			(current?.Version ?? 0) + 1, selection.Definition);
		if (current != null && current.TemplateId == next.TemplateId && current.DefinitionJson == next.DefinitionJson)
			return null;
		if (current != null)
		{
			var today = (await schoolDate.GetSchoolDateAsync(DateTime.UtcNow)).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
			if (await allocations.AnyAsync(seat => seat.VehicleId == vehicleId && (seat.EffectiveTo == null || seat.EffectiveTo > today)))
				throw new BusinessException(TransportErrorCodes.SeatAllocationInUse);
		}
		return next;
	}

	public async Task SaveAsync(TransportVehicleSeatLayout? version)
	{
		if (version != null)
			await versions.InsertAsync(version, autoSave: true);
	}

	public async Task<Dictionary<Guid, VehicleSeatLayoutDto>> GetCurrentAsync(Guid[] vehicleIds)
	{
		if (vehicleIds.Length == 0) return [];
		var query = await versions.GetQueryableAsync();
		var rows = await executor.ToListAsync(query.Where(row => Enumerable.Contains(vehicleIds, row.VehicleId) &&
			!query.Any(other => other.VehicleId == row.VehicleId && other.Version > row.Version)));
		return rows.ToDictionary(row => row.VehicleId, row => new VehicleSeatLayoutDto(row.Id, row.TemplateId,
			row.TemplateName, row.VehicleTypeId, row.Version, row.GetDefinition()));
	}

	private static void ValidateVehicle(Guid vehicleTypeId, int seatingCapacity, Guid typeId, TransportSeatLayoutDefinition definition)
	{
		if (typeId != vehicleTypeId || definition.PhysicalCapacity != seatingCapacity)
			throw new BusinessException(TransportErrorCodes.SeatLayoutCapacityMismatch);
	}
}
