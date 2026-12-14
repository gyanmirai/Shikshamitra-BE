using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Validation;

namespace ShikshaMitra.Transport;

[Authorize]
[RemoteService(false)]
public class TransportVehicleSettingsAppService(
	IRepository<TransportVehicleType, Guid> vehicleTypeRepository,
	IRepository<TransportRequiredVehicleDocument, Guid> requiredDocumentRepository,
	IRepository<TransportServiceType, Guid> serviceTypeRepository,
	IRepository<TransportFuelType, Guid> fuelTypeRepository,
	IReadOnlyRepository<TransportVehicle, Guid> vehicles,
	IReadOnlyRepository<TransportVehicleDocument, Guid> vehicleDocuments,
	IReadOnlyRepository<TransportVehicleMaintenanceRecord, Guid> maintenanceRecords,
	IDataFilter<ISoftDelete> softDeleteFilter,
	ITransportSettingsDependencyLock dependencyLock,
	IRepository<EducationMedium, Guid> academicMediumRepository,
	StudentScopeAccessService studentScopeAccessService,
	TransportRequiredVehicleDocumentDefaults documentDefaults
) : ApplicationService, ITransportVehicleSettingsAppService
{
	public async Task<List<TransportVehicleTypeDto>> GetVehicleTypesAsync(Guid academicMediumId)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(GetVehicleTypesAsync));
		await EnsureDefaultVehicleTypesAsync(academicMediumId);
		var rows = await vehicleTypeRepository.GetListAsync(x => x.AcademicMediumId == academicMediumId);
		return rows.OrderBy(x => x.Name).Select(MapVehicleType).ToList();
	}

	public async Task<TransportVehicleTypeDto> CreateVehicleTypeAsync(Guid academicMediumId, CreateUpdateTransportVehicleTypeDto input)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(CreateVehicleTypeAsync));
		var range = NormalizeSeatRange(input.ApproxSittingRange);
		await EnsureVehicleTypeNameIsUniqueAsync(academicMediumId, input.Name);
		var row = new TransportVehicleType(GuidGenerator.Create(), CurrentTenant.Id, academicMediumId, input.Name, range, input.Description, input.IsActive);
		await vehicleTypeRepository.InsertAsync(row, autoSave: true);
		return MapVehicleType(row);
	}

	public async Task<TransportVehicleTypeDto> UpdateVehicleTypeAsync(Guid vehicleTypeId, Guid academicMediumId, CreateUpdateTransportVehicleTypeDto input)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(UpdateVehicleTypeAsync));
		var row = await GetVehicleTypeForMediumAsync(vehicleTypeId, academicMediumId);
		EnsureConcurrencyStamp(row.ConcurrencyStamp, input.ConcurrencyStamp);
		var range = NormalizeSeatRange(input.ApproxSittingRange, row.ApproxSittingRange);
		await EnsureVehicleTypeNameIsUniqueAsync(academicMediumId, input.Name, vehicleTypeId);
		row.UpdateDetails(input.Name, range, input.Description, input.IsActive);
		await vehicleTypeRepository.UpdateAsync(row, autoSave: true);
		return MapVehicleType(row);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_VehicleType.Delete)]
	public virtual async Task DeleteVehicleTypeAsync(Guid vehicleTypeId, Guid academicMediumId)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(DeleteVehicleTypeAsync));
		await dependencyLock.AcquireAsync();
		var row = await GetVehicleTypeForMediumAsync(vehicleTypeId, academicMediumId);
		using (softDeleteFilter.Disable())
			if (await vehicles.AnyAsync(vehicle => vehicle.VehicleTypeId == vehicleTypeId))
				throw new BusinessException(TransportErrorCodes.VehicleTypeInUse);
		await vehicleTypeRepository.DeleteAsync(row, autoSave: true);
	}

	public async Task<List<TransportRequiredVehicleDocumentDto>> GetRequiredVehicleDocumentsAsync(Guid academicMediumId)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(GetRequiredVehicleDocumentsAsync));
		await documentDefaults.EnsureAsync(academicMediumId);
		var rows = await requiredDocumentRepository.GetListAsync(x => x.AcademicMediumId == academicMediumId);
		return rows.OrderBy(x => x.Name).Select(MapRequiredDocument).ToList();
	}

	public async Task<TransportRequiredVehicleDocumentDto> CreateRequiredVehicleDocumentAsync(Guid academicMediumId, CreateUpdateTransportRequiredVehicleDocumentDto input)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(CreateRequiredVehicleDocumentAsync));
		ValidateName(input.Name, "Document name is required.");
		ValidateDocumentInput(input);
		await EnsureRequiredDocumentNameIsUniqueAsync(academicMediumId, input.Name);
		var row = new TransportRequiredVehicleDocument(GuidGenerator.Create(), CurrentTenant.Id, academicMediumId, input.Name, input.MaxSizeMb, ToCsv(input.AcceptedFormats), input.IsActive);
		await requiredDocumentRepository.InsertAsync(row, autoSave: true);
		return MapRequiredDocument(row);
	}

	public async Task<TransportRequiredVehicleDocumentDto> UpdateRequiredVehicleDocumentAsync(Guid documentId, Guid academicMediumId, CreateUpdateTransportRequiredVehicleDocumentDto input)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(UpdateRequiredVehicleDocumentAsync));
		ValidateName(input.Name, "Document name is required.");
		ValidateDocumentInput(input);
		var row = await GetRequiredDocumentForMediumAsync(documentId, academicMediumId);
		await EnsureRequiredDocumentNameIsUniqueAsync(academicMediumId, input.Name, documentId);
		row.UpdateDetails(input.Name, input.MaxSizeMb, ToCsv(input.AcceptedFormats), input.IsActive);
		await requiredDocumentRepository.UpdateAsync(row, autoSave: true);
		return MapRequiredDocument(row);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_VehicleDocument.Delete)]
	public virtual async Task DeleteRequiredVehicleDocumentAsync(Guid documentId, Guid academicMediumId)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(DeleteRequiredVehicleDocumentAsync));
		await dependencyLock.AcquireAsync();
		var row = await GetRequiredDocumentForMediumAsync(documentId, academicMediumId);
		using (softDeleteFilter.Disable())
			if (await vehicleDocuments.AnyAsync(document => document.RequiredDocumentId == documentId))
				throw new BusinessException(TransportErrorCodes.VehicleDocumentInUse);
		await requiredDocumentRepository.DeleteAsync(row, autoSave: true);
	}

	public async Task<List<TransportServiceTypeDto>> GetServiceTypesAsync(Guid academicMediumId)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(GetServiceTypesAsync));
		await EnsureDefaultServiceTypesAsync(academicMediumId);
		var rows = await serviceTypeRepository.GetListAsync(x => x.AcademicMediumId == academicMediumId);
		return rows.OrderBy(x => x.Name).Select(MapServiceType).ToList();
	}

	public async Task<TransportServiceTypeDto> CreateServiceTypeAsync(Guid academicMediumId, CreateUpdateTransportServiceTypeDto input)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(CreateServiceTypeAsync));
		await EnsureServiceTypeNameIsUniqueAsync(academicMediumId, input.Name);
		var row = new TransportServiceType(GuidGenerator.Create(), CurrentTenant.Id, academicMediumId,
			input.Name, input.Description, input.IsActive, input.DefaultServiceIntervalDays);
		await serviceTypeRepository.InsertAsync(row, autoSave: true);
		return MapServiceType(row);
	}

	public async Task<TransportServiceTypeDto> UpdateServiceTypeAsync(Guid serviceTypeId, Guid academicMediumId, CreateUpdateTransportServiceTypeDto input)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(UpdateServiceTypeAsync));
		await dependencyLock.AcquireAsync();
		var row = await GetServiceTypeForMediumAsync(serviceTypeId, academicMediumId);
		EnsureConcurrencyStamp(row.ConcurrencyStamp, input.ConcurrencyStamp);
		await EnsureServiceTypeNameIsUniqueAsync(academicMediumId, input.Name, serviceTypeId);
		var interval = input.HasDefaultServiceIntervalDays ? input.DefaultServiceIntervalDays : row.DefaultServiceIntervalDays;
		row.UpdateDetails(input.Name, input.Description, input.IsActive, interval);
		await serviceTypeRepository.UpdateAsync(row, autoSave: true);
		return MapServiceType(row);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_ServicingType.Delete)]
	public virtual async Task DeleteServiceTypeAsync(Guid serviceTypeId, Guid academicMediumId)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(DeleteServiceTypeAsync));
		await dependencyLock.AcquireAsync();
		var row = await GetServiceTypeForMediumAsync(serviceTypeId, academicMediumId);
		using (softDeleteFilter.Disable())
		{
			var history = (await maintenanceRecords.GetQueryableAsync())
				.Where(record => record.AcademicMediumId == academicMediumId);
			var names = row.MaintenanceNames().Select(NormalizeMaintenanceList).ToArray();
			var recordedNames = await AsyncExecuter.ToListAsync(history.Select(record => record.ServiceType).Distinct());
			if (recordedNames.Select(NormalizeMaintenanceList).Any(record => names.Any(name => record.Contains(name, StringComparison.Ordinal))))
				throw new BusinessException(TransportErrorCodes.ServiceTypeInUse);

			if (row.LastModificationTime is { } modified)
			{
				// Older maintenance records only stored display names, before renames started retaining aliases.
				var catalog = await serviceTypeRepository.GetListAsync(type => type.AcademicMediumId == academicMediumId);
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

	public async Task<List<TransportFuelTypeDto>> GetFuelTypesAsync(Guid academicMediumId)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(GetFuelTypesAsync));
		await EnsureDefaultFuelTypesAsync(academicMediumId);
		var rows = await fuelTypeRepository.GetListAsync(x => x.AcademicMediumId == academicMediumId);
		return rows.OrderBy(x => x.Name).Select(MapFuelType).ToList();
	}

	public async Task<TransportFuelTypeDto> CreateFuelTypeAsync(Guid academicMediumId, CreateUpdateTransportFuelTypeDto input)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(CreateFuelTypeAsync));
		await EnsureFuelTypeNameIsUniqueAsync(academicMediumId, input.Name);
		var row = new TransportFuelType(GuidGenerator.Create(), CurrentTenant.Id, academicMediumId, input.Name, input.Description, input.IsActive);
		await fuelTypeRepository.InsertAsync(row, autoSave: true);
		return MapFuelType(row);
	}

	public async Task<TransportFuelTypeDto> UpdateFuelTypeAsync(Guid fuelTypeId, Guid academicMediumId, CreateUpdateTransportFuelTypeDto input)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(UpdateFuelTypeAsync));
		var row = await GetFuelTypeForMediumAsync(fuelTypeId, academicMediumId);
		EnsureConcurrencyStamp(row.ConcurrencyStamp, input.ConcurrencyStamp);
		await EnsureFuelTypeNameIsUniqueAsync(academicMediumId, input.Name, fuelTypeId);
		row.UpdateDetails(input.Name, input.Description, input.IsActive);
		await fuelTypeRepository.UpdateAsync(row, autoSave: true);
		return MapFuelType(row);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_FuelType.Delete)]
	public virtual async Task DeleteFuelTypeAsync(Guid fuelTypeId, Guid academicMediumId)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(DeleteFuelTypeAsync));
		await dependencyLock.AcquireAsync();
		var row = await GetFuelTypeForMediumAsync(fuelTypeId, academicMediumId);
		using (softDeleteFilter.Disable())
			if (await vehicles.AnyAsync(vehicle => vehicle.FuelTypeId == fuelTypeId))
				throw new BusinessException(TransportErrorCodes.FuelTypeInUse);
		await fuelTypeRepository.DeleteAsync(row, autoSave: true);
	}

	public async Task<List<TransportOptionDto>> GetVehicleTypeOptionsAsync(Guid academicMediumId) =>
		(await GetVehicleTypesAsync(academicMediumId)).Where(x => x.IsActive).Select(x => ToOption(x.Id, x.Name)).ToList();

	public async Task<List<TransportOptionDto>> GetFuelTypeOptionsAsync(Guid academicMediumId) =>
		(await GetFuelTypesAsync(academicMediumId)).Where(x => x.IsActive).Select(x => ToOption(x.Id, x.Name)).ToList();

	public async Task<List<TransportServiceTypeOptionDto>> GetServiceTypeOptionsAsync(Guid academicMediumId) =>
		(await GetServiceTypesAsync(academicMediumId))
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

	private async Task EnsureCanUseMediumAsync(Guid academicMediumId, string operation)
	{
		await academicMediumRepository.GetAsync(academicMediumId);
		await studentScopeAccessService.EnsureCanAccessMediumAsync(academicMediumId, operation);
	}

	private async Task EnsureDefaultVehicleTypesAsync(Guid academicMediumId)
	{
		using (softDeleteFilter.Disable())
			if (await vehicleTypeRepository.AnyAsync(x => x.AcademicMediumId == academicMediumId))
				return;

		foreach (var item in new[] { ("Bus", "20-60"), ("Van", "8-20"), ("Mini Bus", "12-30") })
		{
			await vehicleTypeRepository.InsertAsync(new TransportVehicleType(GuidGenerator.Create(), CurrentTenant.Id, academicMediumId, item.Item1, item.Item2, null), autoSave: false);
		}
		await CurrentUnitOfWork!.SaveChangesAsync();
	}

	private async Task EnsureDefaultServiceTypesAsync(Guid academicMediumId)
	{
		using (softDeleteFilter.Disable())
			if (await serviceTypeRepository.AnyAsync(x => x.AcademicMediumId == academicMediumId))
				return;

		foreach (var name in new[] { "Regular", "Minor", "Major", "Emergency", "Body Work" })
		{
			await serviceTypeRepository.InsertAsync(new TransportServiceType(GuidGenerator.Create(), CurrentTenant.Id, academicMediumId, name, null), autoSave: false);
		}
		await CurrentUnitOfWork!.SaveChangesAsync();
	}

	private async Task EnsureDefaultFuelTypesAsync(Guid academicMediumId)
	{
		using (softDeleteFilter.Disable())
			if (await fuelTypeRepository.AnyAsync(x => x.AcademicMediumId == academicMediumId))
				return;

		foreach (var name in new[] { "Diesel", "Petrol", "CNG", "Electric" })
		{
			await fuelTypeRepository.InsertAsync(new TransportFuelType(GuidGenerator.Create(), CurrentTenant.Id, academicMediumId, name, null), autoSave: false);
		}
		await CurrentUnitOfWork!.SaveChangesAsync();
	}

	private async Task<TransportVehicleType> GetVehicleTypeForMediumAsync(Guid id, Guid academicMediumId)
	{
		var row = await vehicleTypeRepository.FindAsync(id);
		if (row == null || row.AcademicMediumId != academicMediumId)
		{
			throw new EntityNotFoundException(typeof(TransportVehicleType), id);
		}
		return row;
	}

	private async Task<TransportRequiredVehicleDocument> GetRequiredDocumentForMediumAsync(Guid id, Guid academicMediumId)
	{
		var row = await requiredDocumentRepository.FindAsync(id);
		if (row == null || row.AcademicMediumId != academicMediumId)
		{
			throw new EntityNotFoundException(typeof(TransportRequiredVehicleDocument), id);
		}
		return row;
	}

	private async Task<TransportServiceType> GetServiceTypeForMediumAsync(Guid id, Guid academicMediumId)
	{
		var row = await serviceTypeRepository.FindAsync(id);
		if (row == null || row.AcademicMediumId != academicMediumId)
		{
			throw new EntityNotFoundException(typeof(TransportServiceType), id);
		}
		return row;
	}

	private async Task<TransportFuelType> GetFuelTypeForMediumAsync(Guid id, Guid academicMediumId)
	{
		var row = await fuelTypeRepository.FindAsync(id);
		if (row == null || row.AcademicMediumId != academicMediumId)
		{
			throw new EntityNotFoundException(typeof(TransportFuelType), id);
		}
		return row;
	}

	private async Task EnsureVehicleTypeNameIsUniqueAsync(Guid mediumId, string name, Guid? excludingId = null) =>
		await EnsureNameIsUniqueAsync(await vehicleTypeRepository.GetListAsync(x => x.AcademicMediumId == mediumId && (!excludingId.HasValue || x.Id != excludingId.Value)), name, TransportErrorCodes.VehicleTypeAlreadyExists);

	private async Task EnsureRequiredDocumentNameIsUniqueAsync(Guid mediumId, string name, Guid? excludingId = null) =>
		await EnsureNameIsUniqueAsync(await requiredDocumentRepository.GetListAsync(x => x.AcademicMediumId == mediumId && (!excludingId.HasValue || x.Id != excludingId.Value)), name, TransportErrorCodes.RequiredVehicleDocumentAlreadyExists);

	private async Task EnsureServiceTypeNameIsUniqueAsync(Guid mediumId, string name, Guid? excludingId = null) =>
		await EnsureNameIsUniqueAsync(await serviceTypeRepository.GetListAsync(x => x.AcademicMediumId == mediumId && (!excludingId.HasValue || x.Id != excludingId.Value)), name, TransportErrorCodes.ServiceTypeAlreadyExists);

	private async Task EnsureFuelTypeNameIsUniqueAsync(Guid mediumId, string name, Guid? excludingId = null) =>
		await EnsureNameIsUniqueAsync(await fuelTypeRepository.GetListAsync(x => x.AcademicMediumId == mediumId && (!excludingId.HasValue || x.Id != excludingId.Value)), name, TransportErrorCodes.FuelTypeAlreadyExists);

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
