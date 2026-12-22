using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Validation;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

[Authorize]
[RemoteService(false)]
public class TransportVehicleSettingsAppService(
	IRepository<TransportVehicleType, Guid> vehicleTypeRepository,
	IRepository<TransportRequiredVehicleDocument, Guid> requiredDocumentRepository,
	IRepository<TransportServiceType, Guid> serviceTypeRepository,
	IRepository<TransportFuelType, Guid> fuelTypeRepository,
	IReadOnlyRepository<TransportVehicle, Guid> vehicles,
	IReadOnlyRepository<TransportSeatLayout, Guid> seatLayouts,
	IReadOnlyRepository<TransportVehicleDocument, Guid> vehicleDocuments,
	IReadOnlyRepository<TransportVehicleMaintenanceRecord, Guid> maintenanceRecords,
	IDataFilter<ISoftDelete> softDeleteFilter,
	ITransportSettingsDependencyLock dependencyLock,
	TransportAcademicScope academicScope,
	TransportRequiredVehicleDocumentDefaults documentDefaults
) : ApplicationService, ITransportVehicleSettingsAppService
{
	[UnitOfWork(isTransactional: true)]
	public virtual async Task<List<TransportVehicleTypeDto>> GetVehicleTypesAsync(Guid academicYearId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(GetVehicleTypesAsync));
		await EnsureDefaultVehicleTypesAsync(academicYearId);
		var rows = await vehicleTypeRepository.GetListAsync(x => x.AcademicYearId == academicYearId);
		return rows.OrderBy(x => x.Name).Select(MapVehicleType).ToList();
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportVehicleTypeDto> CreateVehicleTypeAsync(Guid academicYearId, CreateUpdateTransportVehicleTypeDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(CreateVehicleTypeAsync), writing: true);
		await dependencyLock.AcquireAsync();
		var range = NormalizeSeatRange(input.ApproxSittingRange);
		await EnsureVehicleTypeNameIsUniqueAsync(academicYearId, input.Name);
		var row = new TransportVehicleType(GuidGenerator.Create(), CurrentTenant.Id, Guid.Empty, input.Name, range, input.Description, input.IsActive);
		row.SetAcademicYear(academicYearId);
		await vehicleTypeRepository.InsertAsync(row, autoSave: true);
		return MapVehicleType(row);
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportVehicleTypeDto> UpdateVehicleTypeAsync(Guid vehicleTypeId, Guid academicYearId, CreateUpdateTransportVehicleTypeDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(UpdateVehicleTypeAsync), writing: true);
		await dependencyLock.AcquireAsync();
		var row = await GetVehicleTypeForYearAsync(vehicleTypeId, academicYearId);
		EnsureConcurrencyStamp(row.ConcurrencyStamp, input.ConcurrencyStamp);
		var range = NormalizeSeatRange(input.ApproxSittingRange, row.ApproxSittingRange);
		if (NormalizeName(input.Name) != NormalizeName(row.Name))
			await EnsureVehicleTypeNameIsUniqueAsync(academicYearId, input.Name, vehicleTypeId);
		row.UpdateDetails(input.Name, range, input.Description, input.IsActive);
		await vehicleTypeRepository.UpdateAsync(row, autoSave: true);
		return MapVehicleType(row);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_VehicleType.Delete)]
	public virtual async Task DeleteVehicleTypeAsync(Guid vehicleTypeId, Guid academicYearId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(DeleteVehicleTypeAsync), writing: true);
		await dependencyLock.AcquireAsync();
		var row = await GetVehicleTypeForYearAsync(vehicleTypeId, academicYearId);
		using (softDeleteFilter.Disable())
			if (await vehicles.AnyAsync(vehicle => vehicle.VehicleTypeId == vehicleTypeId) ||
				await seatLayouts.AnyAsync(layout => layout.VehicleTypeId == vehicleTypeId))
				throw new BusinessException(TransportErrorCodes.VehicleTypeInUse);
		await vehicleTypeRepository.DeleteAsync(row, autoSave: true);
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<List<TransportRequiredVehicleDocumentDto>> GetRequiredVehicleDocumentsAsync(Guid academicYearId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(GetRequiredVehicleDocumentsAsync));
		await documentDefaults.EnsureAsync(academicYearId);
		var rows = await requiredDocumentRepository.GetListAsync(x => x.AcademicYearId == academicYearId);
		return rows.OrderBy(x => x.Name).Select(MapRequiredDocument).ToList();
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportRequiredVehicleDocumentDto> CreateRequiredVehicleDocumentAsync(Guid academicYearId, CreateUpdateTransportRequiredVehicleDocumentDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(CreateRequiredVehicleDocumentAsync), writing: true);
		await dependencyLock.AcquireAsync();
		ValidateName(input.Name, "Document name is required.");
		ValidateDocumentInput(input);
		await EnsureRequiredDocumentNameIsUniqueAsync(academicYearId, input.Name);
		var row = new TransportRequiredVehicleDocument(GuidGenerator.Create(), CurrentTenant.Id, Guid.Empty, input.Name, input.MaxSizeMb, ToCsv(input.AcceptedFormats), input.IsActive);
		row.SetAcademicYear(academicYearId);
		await requiredDocumentRepository.InsertAsync(row, autoSave: true);
		return MapRequiredDocument(row);
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportRequiredVehicleDocumentDto> UpdateRequiredVehicleDocumentAsync(Guid documentId, Guid academicYearId, CreateUpdateTransportRequiredVehicleDocumentDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(UpdateRequiredVehicleDocumentAsync), writing: true);
		await dependencyLock.AcquireAsync();
		ValidateName(input.Name, "Document name is required.");
		ValidateDocumentInput(input);
		var row = await GetRequiredDocumentForYearAsync(documentId, academicYearId);
		if (NormalizeName(input.Name) != NormalizeName(row.Name))
			await EnsureRequiredDocumentNameIsUniqueAsync(academicYearId, input.Name, documentId);
		row.UpdateDetails(input.Name, input.MaxSizeMb, ToCsv(input.AcceptedFormats), input.IsActive);
		await requiredDocumentRepository.UpdateAsync(row, autoSave: true);
		return MapRequiredDocument(row);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_VehicleDocument.Delete)]
	public virtual async Task DeleteRequiredVehicleDocumentAsync(Guid documentId, Guid academicYearId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(DeleteRequiredVehicleDocumentAsync), writing: true);
		await dependencyLock.AcquireAsync();
		var row = await GetRequiredDocumentForYearAsync(documentId, academicYearId);
		using (softDeleteFilter.Disable())
			if (await vehicleDocuments.AnyAsync(document => document.RequiredDocumentId == documentId))
				throw new BusinessException(TransportErrorCodes.VehicleDocumentInUse);
		await requiredDocumentRepository.DeleteAsync(row, autoSave: true);
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<List<TransportServiceTypeDto>> GetServiceTypesAsync(Guid academicYearId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(GetServiceTypesAsync));
		await EnsureDefaultServiceTypesAsync(academicYearId);
		var rows = await serviceTypeRepository.GetListAsync(x => x.AcademicYearId == academicYearId);
		return rows.OrderBy(x => x.Name).Select(MapServiceType).ToList();
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportServiceTypeDto> CreateServiceTypeAsync(Guid academicYearId, CreateUpdateTransportServiceTypeDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(CreateServiceTypeAsync), writing: true);
		await dependencyLock.AcquireAsync();
		await EnsureServiceTypeNameIsUniqueAsync(academicYearId, input.Name);
		var row = new TransportServiceType(GuidGenerator.Create(), CurrentTenant.Id, Guid.Empty,
			input.Name, input.Description, input.IsActive, input.DefaultServiceIntervalDays);
		row.SetAcademicYear(academicYearId);
		await serviceTypeRepository.InsertAsync(row, autoSave: true);
		return MapServiceType(row);
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportServiceTypeDto> UpdateServiceTypeAsync(Guid serviceTypeId, Guid academicYearId, CreateUpdateTransportServiceTypeDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(UpdateServiceTypeAsync), writing: true);
		await dependencyLock.AcquireAsync();
		var row = await GetServiceTypeForYearAsync(serviceTypeId, academicYearId);
		EnsureConcurrencyStamp(row.ConcurrencyStamp, input.ConcurrencyStamp);
		if (NormalizeName(input.Name) != NormalizeName(row.Name))
			await EnsureServiceTypeNameIsUniqueAsync(academicYearId, input.Name, serviceTypeId);
		var interval = input.HasDefaultServiceIntervalDays ? input.DefaultServiceIntervalDays : row.DefaultServiceIntervalDays;
		row.UpdateDetails(input.Name, input.Description, input.IsActive, interval);
		await serviceTypeRepository.UpdateAsync(row, autoSave: true);
		return MapServiceType(row);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_ServicingType.Delete)]
	public virtual async Task DeleteServiceTypeAsync(Guid serviceTypeId, Guid academicYearId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(DeleteServiceTypeAsync), writing: true);
		await dependencyLock.AcquireAsync();
		var row = await GetServiceTypeForYearAsync(serviceTypeId, academicYearId);
		using (softDeleteFilter.Disable())
		{
			var history = (await maintenanceRecords.GetQueryableAsync())
				.Where(record => record.AcademicYearId == academicYearId);
			var names = row.MaintenanceNames().Select(NormalizeMaintenanceList).ToArray();
			var recordedNames = await AsyncExecuter.ToListAsync(history.Select(record => record.ServiceType).Distinct());
			if (recordedNames.Select(NormalizeMaintenanceList).Any(record => names.Any(name => record.Contains(name, StringComparison.Ordinal))))
				throw new BusinessException(TransportErrorCodes.ServiceTypeInUse);

			if (row.LastModificationTime is { } modified)
			{
				// Older maintenance records only stored display names, before renames started retaining aliases.
				var catalog = await serviceTypeRepository.GetListAsync(type => type.AcademicYearId == academicYearId);
				var known = catalog.SelectMany(type => type.MaintenanceNames()).SelectMany(SplitMaintenanceTypes)
					.Select(NormalizeName).ToHashSet(StringComparer.Ordinal);
				var legacyNames = await AsyncExecuter.ToListAsync(history
					.Where(record => record.CreationTime >= row.CreationTime && record.CreationTime <= modified)
					.Select(record => record.ServiceType).Distinct());
				if (legacyNames.SelectMany(SplitMaintenanceTypes).Any(name => !known.Contains(NormalizeName(name))))
					throw new BusinessException(TransportErrorCodes.ServiceTypeUsageUnknown);
			}
		}
		await serviceTypeRepository.DeleteAsync(row, autoSave: true);
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<List<TransportFuelTypeDto>> GetFuelTypesAsync(Guid academicYearId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(GetFuelTypesAsync));
		await EnsureDefaultFuelTypesAsync(academicYearId);
		var rows = await fuelTypeRepository.GetListAsync(x => x.AcademicYearId == academicYearId);
		return rows.OrderBy(x => x.Name).Select(MapFuelType).ToList();
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportFuelTypeDto> CreateFuelTypeAsync(Guid academicYearId, CreateUpdateTransportFuelTypeDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(CreateFuelTypeAsync), writing: true);
		await dependencyLock.AcquireAsync();
		await EnsureFuelTypeNameIsUniqueAsync(academicYearId, input.Name);
		var row = new TransportFuelType(GuidGenerator.Create(), CurrentTenant.Id, Guid.Empty, input.Name, input.Description, input.IsActive);
		row.SetAcademicYear(academicYearId);
		await fuelTypeRepository.InsertAsync(row, autoSave: true);
		return MapFuelType(row);
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportFuelTypeDto> UpdateFuelTypeAsync(Guid fuelTypeId, Guid academicYearId, CreateUpdateTransportFuelTypeDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(UpdateFuelTypeAsync), writing: true);
		await dependencyLock.AcquireAsync();
		var row = await GetFuelTypeForYearAsync(fuelTypeId, academicYearId);
		EnsureConcurrencyStamp(row.ConcurrencyStamp, input.ConcurrencyStamp);
		if (NormalizeName(input.Name) != NormalizeName(row.Name))
			await EnsureFuelTypeNameIsUniqueAsync(academicYearId, input.Name, fuelTypeId);
		row.UpdateDetails(input.Name, input.Description, input.IsActive);
		await fuelTypeRepository.UpdateAsync(row, autoSave: true);
		return MapFuelType(row);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_FuelType.Delete)]
	public virtual async Task DeleteFuelTypeAsync(Guid fuelTypeId, Guid academicYearId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(DeleteFuelTypeAsync), writing: true);
		await dependencyLock.AcquireAsync();
		var row = await GetFuelTypeForYearAsync(fuelTypeId, academicYearId);
		using (softDeleteFilter.Disable())
			if (await vehicles.AnyAsync(vehicle => vehicle.FuelTypeId == fuelTypeId))
				throw new BusinessException(TransportErrorCodes.FuelTypeInUse);
		await fuelTypeRepository.DeleteAsync(row, autoSave: true);
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<List<TransportOptionDto>> GetVehicleTypeOptionsAsync(Guid academicYearId) =>
		(await GetVehicleTypesAsync(academicYearId)).Where(x => x.IsActive).Select(x => ToOption(x.Id, x.Name)).ToList();

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<List<TransportOptionDto>> GetFuelTypeOptionsAsync(Guid academicYearId) =>
		(await GetFuelTypesAsync(academicYearId)).Where(x => x.IsActive).Select(x => ToOption(x.Id, x.Name)).ToList();

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<List<TransportServiceTypeOptionDto>> GetServiceTypeOptionsAsync(Guid academicYearId) =>
		(await GetServiceTypesAsync(academicYearId))
			.Where(x => x.IsActive)
			.Select(x => new TransportServiceTypeOptionDto
			{
				Id = x.Id,
				Label = x.Name,
				Value = x.Id.ToString(),
				Name = x.Name,
				DefaultServiceIntervalDays = x.DefaultServiceIntervalDays
			})
			.ToList();

	private Task EnsureCanUseYearAsync(Guid academicYearId, string operation, bool writing = false) =>
		academicScope.EnsureAsync(academicYearId, operation, writing);

	private async Task EnsureDefaultVehicleTypesAsync(Guid academicYearId)
	{
		using (softDeleteFilter.Disable())
		{
			if (await vehicleTypeRepository.AnyAsync(x => x.AcademicYearId == academicYearId))
				return;
		}

		using var unit = UnitOfWorkManager.Begin(requiresNew: UnitOfWorkManager.Current?.Options.IsTransactional != true, isTransactional: true);
		await dependencyLock.AcquireAsync();
		using (softDeleteFilter.Disable())
		{
			if (await vehicleTypeRepository.AnyAsync(x => x.AcademicYearId == academicYearId))
			{
				await unit.CompleteAsync();
				return;
			}
		}

		foreach (var item in new[] { ("Bus", "20-60"), ("Van", "8-20"), ("Mini Bus", "12-30") })
		{
			var row = new TransportVehicleType(GuidGenerator.Create(), CurrentTenant.Id, Guid.Empty, item.Item1, item.Item2, null);
			row.SetAcademicYear(academicYearId);
			await vehicleTypeRepository.InsertAsync(row, autoSave: false);
		}
		await unit.SaveChangesAsync();
		await unit.CompleteAsync();
	}

	private async Task EnsureDefaultServiceTypesAsync(Guid academicYearId)
	{
		using (softDeleteFilter.Disable())
		{
			if (await serviceTypeRepository.AnyAsync(x => x.AcademicYearId == academicYearId))
				return;
		}

		using var unit = UnitOfWorkManager.Begin(requiresNew: UnitOfWorkManager.Current?.Options.IsTransactional != true, isTransactional: true);
		await dependencyLock.AcquireAsync();
		using (softDeleteFilter.Disable())
		{
			if (await serviceTypeRepository.AnyAsync(x => x.AcademicYearId == academicYearId))
			{
				await unit.CompleteAsync();
				return;
			}
		}

		foreach (var name in new[] { "Regular", "Minor", "Major", "Emergency", "Body Work" })
		{
			var row = new TransportServiceType(GuidGenerator.Create(), CurrentTenant.Id, Guid.Empty, name, null);
			row.SetAcademicYear(academicYearId);
			await serviceTypeRepository.InsertAsync(row, autoSave: false);
		}
		await unit.SaveChangesAsync();
		await unit.CompleteAsync();
	}

	private async Task EnsureDefaultFuelTypesAsync(Guid academicYearId)
	{
		using (softDeleteFilter.Disable())
		{
			if (await fuelTypeRepository.AnyAsync(x => x.AcademicYearId == academicYearId))
				return;
		}

		using var unit = UnitOfWorkManager.Begin(requiresNew: UnitOfWorkManager.Current?.Options.IsTransactional != true, isTransactional: true);
		await dependencyLock.AcquireAsync();
		using (softDeleteFilter.Disable())
		{
			if (await fuelTypeRepository.AnyAsync(x => x.AcademicYearId == academicYearId))
			{
				await unit.CompleteAsync();
				return;
			}
		}

		foreach (var name in new[] { "Diesel", "Petrol", "CNG", "Electric" })
		{
			var row = new TransportFuelType(GuidGenerator.Create(), CurrentTenant.Id, Guid.Empty, name, null);
			row.SetAcademicYear(academicYearId);
			await fuelTypeRepository.InsertAsync(row, autoSave: false);
		}
		await unit.SaveChangesAsync();
		await unit.CompleteAsync();
	}

	private async Task<TransportVehicleType> GetVehicleTypeForYearAsync(Guid id, Guid academicYearId)
	{
		var row = await vehicleTypeRepository.FindAsync(id);
		if (row == null || row.AcademicYearId != academicYearId)
		{
			throw new EntityNotFoundException(typeof(TransportVehicleType), id);
		}
		return row;
	}

	private async Task<TransportRequiredVehicleDocument> GetRequiredDocumentForYearAsync(Guid id, Guid academicYearId)
	{
		var row = await requiredDocumentRepository.FindAsync(id);
		if (row == null || row.AcademicYearId != academicYearId)
		{
			throw new EntityNotFoundException(typeof(TransportRequiredVehicleDocument), id);
		}
		return row;
	}

	private async Task<TransportServiceType> GetServiceTypeForYearAsync(Guid id, Guid academicYearId)
	{
		var row = await serviceTypeRepository.FindAsync(id);
		if (row == null || row.AcademicYearId != academicYearId)
		{
			throw new EntityNotFoundException(typeof(TransportServiceType), id);
		}
		return row;
	}

	private async Task<TransportFuelType> GetFuelTypeForYearAsync(Guid id, Guid academicYearId)
	{
		var row = await fuelTypeRepository.FindAsync(id);
		if (row == null || row.AcademicYearId != academicYearId)
		{
			throw new EntityNotFoundException(typeof(TransportFuelType), id);
		}
		return row;
	}

	private async Task EnsureVehicleTypeNameIsUniqueAsync(Guid yearId, string name, Guid? excludingId = null) =>
		await EnsureNameIsUniqueAsync(await vehicleTypeRepository.GetListAsync(x => x.AcademicYearId == yearId && (!excludingId.HasValue || x.Id != excludingId.Value)), name, TransportErrorCodes.VehicleTypeAlreadyExists);

	private async Task EnsureRequiredDocumentNameIsUniqueAsync(Guid yearId, string name, Guid? excludingId = null) =>
		await EnsureNameIsUniqueAsync(await requiredDocumentRepository.GetListAsync(x => x.AcademicYearId == yearId && (!excludingId.HasValue || x.Id != excludingId.Value)), name, TransportErrorCodes.RequiredVehicleDocumentAlreadyExists);

	private async Task EnsureServiceTypeNameIsUniqueAsync(Guid yearId, string name, Guid? excludingId = null) =>
		await EnsureNameIsUniqueAsync(await serviceTypeRepository.GetListAsync(x => x.AcademicYearId == yearId && (!excludingId.HasValue || x.Id != excludingId.Value)), name, TransportErrorCodes.ServiceTypeAlreadyExists);

	private async Task EnsureFuelTypeNameIsUniqueAsync(Guid yearId, string name, Guid? excludingId = null) =>
		await EnsureNameIsUniqueAsync(await fuelTypeRepository.GetListAsync(x => x.AcademicYearId == yearId && (!excludingId.HasValue || x.Id != excludingId.Value)), name, TransportErrorCodes.FuelTypeAlreadyExists);

	private static Task EnsureNameIsUniqueAsync<T>(IEnumerable<T> rows, string name, string errorCode)
	{
		if (rows.Any(row => NormalizeName((string)row!.GetType().GetProperty("Name")!.GetValue(row)!) == NormalizeName(name)))
		{
			throw new BusinessException(errorCode).WithData("Name", name);
		}

		return Task.CompletedTask;
	}

	private static void EnsureConcurrencyStamp(string currentStamp, string? suppliedStamp)
	{
		if (suppliedStamp != null && !string.Equals(currentStamp, suppliedStamp, StringComparison.Ordinal))
		{
			throw new AbpDbConcurrencyException();
		}
	}

	private static string? NormalizeSeatRange(string? input, string? current = null)
	{
		var range = input?.Trim();
		if (string.IsNullOrEmpty(range))
		{
			return null;
		}

		if (string.Equals(range, current, StringComparison.Ordinal))
		{
			return current;
		}

		var limits = range.Split('-', 3, StringSplitOptions.TrimEntries);
		if (limits.Length == 2 &&
			int.TryParse(limits[0], NumberStyles.None, CultureInfo.InvariantCulture, out var minimum) &&
			int.TryParse(limits[1], NumberStyles.None, CultureInfo.InvariantCulture, out var maximum) &&
			minimum <= maximum && maximum <= 100)
		{
			return FormattableString.Invariant($"{minimum}-{maximum}");
		}

		throw new AbpValidationException([
			new ValidationResult("Enter both seat limits as whole numbers between 0 and 100, with the minimum no greater than the maximum.",
				[nameof(CreateUpdateTransportVehicleTypeDto.ApproxSittingRange)])
		]);
	}

	private static void ValidateName(string name, string message)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			throw new UserFriendlyException(message);
		}
	}

	private static void ValidateDocumentInput(CreateUpdateTransportRequiredVehicleDocumentDto input)
	{
		if (input.MaxSizeMb <= 0 || input.MaxSizeMb > 10)
		{
			throw new UserFriendlyException("Document size must be between 1 and 10 MB.");
		}

		if (input.AcceptedFormats.Count == 0)
		{
			throw new UserFriendlyException("At least one accepted format is required.");
		}
	}

	private static TransportVehicleTypeDto MapVehicleType(TransportVehicleType row) => new()
	{
		Id = row.Id,
		ConcurrencyStamp = row.ConcurrencyStamp,
		AcademicYearId = row.AcademicYearId ?? Guid.Empty,
		AcademicMediumId = row.AcademicMediumId,
		Name = row.Name,
		TypeName = row.Name,
		ApproxSittingRange = row.ApproxSittingRange,
		Description = row.Description,
		IsActive = row.IsActive,
		CreationTime = row.CreationTime,
		CreatorId = row.CreatorId,
		LastModificationTime = row.LastModificationTime,
		LastModifierId = row.LastModifierId
	};

	private static TransportRequiredVehicleDocumentDto MapRequiredDocument(TransportRequiredVehicleDocument row)
	{
		var acceptedFormats = FromCsv(row.AcceptedFormatsCsv);
		return new TransportRequiredVehicleDocumentDto
		{
			Id = row.Id,
			AcademicYearId = row.AcademicYearId ?? Guid.Empty,
			AcademicMediumId = row.AcademicMediumId,
			Name = row.Name,
			DocumentName = row.Name,
			MaxSizeMb = row.MaxSizeMb,
			DocumentSize = row.MaxSizeMb,
			AcceptedFormats = acceptedFormats,
			AcceptedFormat = acceptedFormats,
			IsRequired = row.IsRequired,
			Required = row.IsRequired,
			IsActive = row.IsActive,
			CreationTime = row.CreationTime,
			CreatorId = row.CreatorId,
			LastModificationTime = row.LastModificationTime,
			LastModifierId = row.LastModifierId
		};
	}

	private static TransportServiceTypeDto MapServiceType(TransportServiceType row) => new()
	{
		Id = row.Id,
		ConcurrencyStamp = row.ConcurrencyStamp,
		DefaultServiceIntervalDays = row.DefaultServiceIntervalDays,
		AcademicYearId = row.AcademicYearId ?? Guid.Empty,
		AcademicMediumId = row.AcademicMediumId,
		Name = row.Name,
		TypeName = row.Name,
		Description = row.Description,
		IsActive = row.IsActive,
		CreationTime = row.CreationTime,
		CreatorId = row.CreatorId,
		LastModificationTime = row.LastModificationTime,
		LastModifierId = row.LastModifierId
	};

	private static TransportFuelTypeDto MapFuelType(TransportFuelType row) => new()
	{
		Id = row.Id,
		ConcurrencyStamp = row.ConcurrencyStamp,
		AcademicYearId = row.AcademicYearId ?? Guid.Empty,
		AcademicMediumId = row.AcademicMediumId,
		Name = row.Name,
		TypeName = row.Name,
		Description = row.Description,
		IsActive = row.IsActive,
		CreationTime = row.CreationTime,
		CreatorId = row.CreatorId,
		LastModificationTime = row.LastModificationTime,
		LastModifierId = row.LastModifierId
	};

	private static TransportOptionDto ToOption(Guid id, string name) => new()
	{
		Id = id,
		Label = name,
		Value = id.ToString(),
		Name = name
	};

	private static string ToCsv(IEnumerable<int> values) =>
		string.Join(",", values.Distinct().OrderBy(x => x));

	private static List<int> FromCsv(string value) =>
		value.Split(',', StringSplitOptions.RemoveEmptyEntries)
			.Select(part => int.TryParse(part.Trim(), out var parsed) ? parsed : (int?)null)
			.Where(parsed => parsed.HasValue)
			.Select(parsed => parsed!.Value)
			.ToList();

	internal static string[] SplitMaintenanceTypes(string value) =>
		value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

	private static string NormalizeMaintenanceList(string value) =>
		$",{string.Join(',', SplitMaintenanceTypes(value).Select(NormalizeName))},";

	internal static string NormalizeName(string value) =>
		string.Join(" ", value.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
}
