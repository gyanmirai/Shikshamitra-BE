using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HostTenants;
using ShikshaMitra.TenantSettings.InitialSetup;
using ShikshaMitra.Transport.Notifications;
using System.Linq;
using System.Threading.Tasks;
using System;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

public partial class TransportVehicleAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.VehicleManagement.Add)]
	public async Task<PagedResultDto<TransportProviderDto>> GetProvidersAsync(TransportProviderListRequestDto input)
	{
		input.AcademicYearId = await academicScope.ResolveYearIdAsync(input.AcademicYearId, input.AcademicMediumId);
		await EnsureCanUseYearAsync(input.AcademicYearId, nameof(GetProvidersAsync));
		var query = (await providerRepository.GetQueryableAsync()).Where(x => x.AcademicYearId == input.AcademicYearId);
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = TransportProvider.NormalizeName(input.Search);
			query = query.Where(x => x.NormalizedName.Contains(search));
		}

		var totalCount = await AsyncExecuter.CountAsync(query);
		var items = await AsyncExecuter.ToListAsync(query.OrderBy(x => x.NormalizedName).ThenBy(x => x.Id)
			.Skip(input.SkipCount).Take(input.NormalizedPageSize).Select(x => new TransportProviderDto(x.Id, x.Name)));
		return new PagedResultDto<TransportProviderDto>(totalCount, items);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Transport.VehicleManagement.Add)]
	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportVehicleDto> CreateAsync(Guid academicYearId, RegisterTransportVehicleDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(CreateAsync), writing: true);
		await dependencyLock.AcquireAsync();
		await EnsureVehicleTypeCanBeSelectedAsync(academicYearId, input.VehicleTypeId);
		await EnsureFuelTypeCanBeSelectedAsync(academicYearId, input.FuelTypeId);
		await EnsureRegistrationIsUniqueAsync(academicYearId, input.RegistrationNo);
		var vehicleId = GuidGenerator.Create();
		var layoutVersion = input.SeatLayout == null ? null : await seatLayouts.PrepareAsync(vehicleId, CurrentTenant.Id,
			academicYearId, input.VehicleTypeId, input.SeatingCapacity, input.SeatLayout);

		var ownership = input.OwnershipType == null ? (TransportVehicleOwnershipType?)null :
			Enum.Parse<TransportVehicleOwnershipType>(input.OwnershipType);
		var provider = ownership == TransportVehicleOwnershipType.ThirdParty
			? await ResolveProviderAsync(academicYearId, input.TransportProviderName!)
			: null;
		var owner = ownership switch
		{
			TransportVehicleOwnershipType.SchoolOwned => await GetSchoolNameAsync(input.Owner),
			TransportVehicleOwnershipType.ThirdParty => string.IsNullOrWhiteSpace(input.RegisteredOwnerName) ? provider!.Name : input.RegisteredOwnerName,
			_ => input.Owner ?? string.Empty
		};

		var vehicle = new TransportVehicle(
			vehicleId, CurrentTenant.Id, Guid.Empty, input.RegistrationNo,
			input.VehicleNo, input.VehicleName, input.VehicleTypeId, input.VehicleCompany, input.Model,
			input.YearOfManufacture, input.SeatingCapacity, input.VehicleColor, input.SchoolAssignedNo,
			owner, input.FuelTypeId, input.IsAc, input.Description);
		vehicle.SetAcademicYear(academicYearId);
		if (ownership.HasValue)
			vehicle.SetRegistrationOwnership(ownership.Value, provider, input.RegisteredOwnerName);

		await vehicleRepository.InsertAsync(vehicle, autoSave: true);
		await seatLayouts.SaveAsync(layoutVersion);
		await LazyServiceProvider.LazyGetRequiredService<TransportWorkflowNotificationCapture>().CaptureAsync(TransportNotificationEventKeys.VehicleRegistered, vehicle.Id);
		return (await MapVehiclesAsync([vehicle])).Single();
	}

	private async Task<TransportProvider> ResolveProviderAsync(Guid academicYearId, string name)
	{
		var normalizedName = TransportProvider.NormalizeName(name);
		var providers = await providerRepository.GetQueryableAsync();
		var provider = await AsyncExecuter.FirstOrDefaultAsync(providers
			.Where(x => x.AcademicYearId == academicYearId && x.NormalizedName == normalizedName)
			.OrderBy(x => x.CreationTime).ThenBy(x => x.Id));
		if (provider != null)
			return provider;
		provider = new TransportProvider(GuidGenerator.Create(), CurrentTenant.Id, Guid.Empty, name);
		provider.SetAcademicYear(academicYearId);
		return await providerRepository.InsertAsync(provider);
	}

	private async Task<string> GetSchoolNameAsync(string? fallback)
	{
		if (CurrentTenant.Id is not Guid tenantId)
			return fallback ?? string.Empty;
		var tenant = await tenantRepository.FindAsync(tenantId);
		if (tenant == null)
			return fallback ?? string.Empty;
		var schoolName = InitialSetupStatusReader.ReadTenantText(tenant, HostTenantConsts.InstituteNameProperty).Trim();
		return schoolName.Length is > 0 and <= 100 ? schoolName : tenant.Name;
	}
}
