using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

[Authorize]
[RemoteService(false)]
public class TransportSeatLayoutAppService(
	IRepository<TransportSeatLayout, Guid> layouts,
	IReadOnlyRepository<TransportVehicleType, Guid> types,
	TransportAcademicScope academicScope,
	ITransportSettingsDependencyLock dependencyLock) : ApplicationService, ITransportSeatLayoutAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_VehicleType.View)]
	public virtual async Task<List<TransportSeatLayoutDto>> GetListAsync(Guid yearId)
	{
		await academicScope.EnsureAsync(yearId, nameof(GetListAsync));
		return await ReadAsync(yearId, null);
	}

	[Authorize(ShikshaMitraSubModulePermissions.VehicleManagement)]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.VehicleManagement.Add)]
	public virtual async Task<List<TransportSeatLayoutDto>> GetOptionsAsync(Guid yearId, Guid vehicleTypeId)
	{
		await academicScope.EnsureAsync(yearId, nameof(GetOptionsAsync));
		return await ReadAsync(yearId, vehicleTypeId);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_VehicleType.View)]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_VehicleType.Add)]
	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportSeatLayoutDto> CreateAsync(Guid yearId, SaveTransportSeatLayoutDto input)
	{
		await academicScope.EnsureAsync(yearId, nameof(CreateAsync), true);
		await dependencyLock.AcquireAsync();
		var type = await ValidateAsync(yearId, input);
		var row = new TransportSeatLayout(GuidGenerator.Create(), CurrentTenant.Id, yearId, type.Id, input.Name, input.Definition, input.IsActive);
		await layouts.InsertAsync(row, autoSave: true);
		return Map(row, type.Name);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_VehicleType.View)]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_VehicleType.Add)]
	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportSeatLayoutDto> UpdateAsync(Guid yearId, Guid id, SaveTransportSeatLayoutDto input)
	{
		await academicScope.EnsureAsync(yearId, nameof(UpdateAsync), true);
		await dependencyLock.AcquireAsync();
		var row = await layouts.FindAsync(id);
		if (row == null || row.AcademicYearId != yearId || row.TenantId != CurrentTenant.Id)
			throw new EntityNotFoundException(typeof(TransportSeatLayout), id);
		if (input.ConcurrencyStamp != row.ConcurrencyStamp)
			throw new AbpDbConcurrencyException();
		var type = await ValidateAsync(yearId, input, row.Id);
		row.Update(type.Id, input.Name, input.Definition, input.IsActive);
		await layouts.UpdateAsync(row, autoSave: true);
		return Map(row, type.Name);
	}

	private async Task<List<TransportSeatLayoutDto>> ReadAsync(Guid yearId, Guid? vehicleTypeId)
	{
		var typeQuery = await types.GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(
			from row in await layouts.GetQueryableAsync()
			join type in typeQuery on row.VehicleTypeId equals type.Id
			where row.TenantId == CurrentTenant.Id && type.TenantId == CurrentTenant.Id &&
				row.AcademicYearId == yearId && type.AcademicYearId == yearId &&
				(!vehicleTypeId.HasValue || row.VehicleTypeId == vehicleTypeId && row.IsActive && type.IsActive)
			orderby row.Name, row.Id
			select new { Row = row, TypeName = type.Name });
		return rows.Select(item => Map(item.Row, item.TypeName)).ToList();
	}

	private async Task<TransportVehicleType> ValidateAsync(Guid yearId, SaveTransportSeatLayoutDto input, Guid? excluding = null)
	{
		if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 100 || input.Definition == null)
			throw new BusinessException(TransportErrorCodes.SeatLayoutInvalid);
		input.Definition.Validate();
		var type = await types.FindAsync(input.VehicleTypeId);
		if (type == null || type.TenantId != CurrentTenant.Id || type.AcademicYearId != yearId || input.IsActive && !type.IsActive)
			throw new BusinessException(TransportErrorCodes.SeatLayoutUnavailable);
		var normalizedName = TransportSeatLayout.NormalizeName(input.Name);
		if (await layouts.AnyAsync(row => row.TenantId == CurrentTenant.Id && row.AcademicYearId == yearId &&
			row.NormalizedName == normalizedName && (!excluding.HasValue || row.Id != excluding.Value)))
			throw new BusinessException(TransportErrorCodes.SeatLayoutAlreadyExists);
		return type;
	}

	private static TransportSeatLayoutDto Map(TransportSeatLayout row, string typeName) =>
		new(row.Id, row.Name, row.VehicleTypeId, typeName, row.GetDefinition(), row.IsActive, row.ConcurrencyStamp);
}
