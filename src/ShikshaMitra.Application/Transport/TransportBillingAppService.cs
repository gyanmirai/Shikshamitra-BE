using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Localization;
using ShikshaMitra.Localization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

[Authorize]
[RemoteService(false)]
public class TransportBillingAppService(
	IRepository<TransportZoneArea, Guid> zoneAreaRepository,
	IReadOnlyRepository<TransportStop, Guid> stops,
	IDataFilter<ISoftDelete> softDeleteFilter,
	IRepository<TransportFeeConfiguration, Guid> feeConfigurationRepository,
	IRepository<TransportFeeRun, Guid> feeRunRepository,
	IRepository<TransportFeeDue, Guid> feeDueRepository,
	IRepository<TransportMember, Guid> memberRepository,
	IRepository<EducationMedium, Guid> academicMediumRepository,
	StudentScopeAccessService studentScopeAccessService,
	TransportAcademicScope academicScope,
	ITransportSettingsDependencyLock dependencyLock,
	IStringLocalizer<ShikshaMitraResource> messages
) : ApplicationService, ITransportBillingAppService
{
	public async Task<List<TransportZoneAreaDto>> GetZoneAreasAsync(Guid academicYearId)
	{
		await academicScope.EnsureAsync(academicYearId, nameof(GetZoneAreasAsync));
		var rows = await zoneAreaRepository.GetListAsync(row => row.AcademicYearId == academicYearId);
		return rows.OrderBy(row => row.Name).Select(MapZoneArea).ToList();
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportZoneAreaDto> CreateZoneAreaAsync(Guid academicYearId, CreateUpdateTransportZoneAreaDto input)
	{
		await academicScope.EnsureAsync(academicYearId, nameof(CreateZoneAreaAsync), writing: true);
		await dependencyLock.AcquireAsync();
		var name = NormalizeRequiredName(input.ZoneName ?? input.Name, "Zone/area name is required.");
		await EnsureZoneAreaNameUniqueAsync(academicYearId, name);

		var row = new TransportZoneArea(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			Guid.Empty,
			name,
			input.Description,
			input.IsActive);

		row.SetAcademicYear(academicYearId);
		await zoneAreaRepository.InsertAsync(row, autoSave: true);
		return MapZoneArea(row);
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportZoneAreaDto> UpdateZoneAreaAsync(Guid zoneAreaId, Guid academicYearId, CreateUpdateTransportZoneAreaDto input)
	{
		await academicScope.EnsureAsync(academicYearId, nameof(UpdateZoneAreaAsync), writing: true);
		await dependencyLock.AcquireAsync();
		var name = NormalizeRequiredName(input.ZoneName ?? input.Name, "Zone/area name is required.");
		var row = await GetZoneAreaForYearAsync(zoneAreaId, academicYearId);
		await EnsureZoneAreaNameUniqueAsync(academicYearId, name, zoneAreaId);

		row.UpdateDetails(name, input.Description, input.IsActive);
		await zoneAreaRepository.UpdateAsync(row, autoSave: true);
		return MapZoneArea(row);
	}

	[UnitOfWork(isTransactional: true)]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_ZoneAreaConfiguration.Delete)]
	public virtual async Task DeleteZoneAreaAsync(Guid zoneAreaId, Guid academicYearId, string? concurrencyStamp = null)
	{
		await academicScope.EnsureAsync(academicYearId, nameof(DeleteZoneAreaAsync), writing: true);
		await dependencyLock.AcquireAsync();
		var row = await GetZoneAreaForYearAsync(zoneAreaId, academicYearId);
		TransportVehicleSettingsAppService.EnsureDeletionConcurrencyStamp(row.ConcurrencyStamp, concurrencyStamp);
		TransportVehicleSettingsAppService.EnsureCanDelete(await ZoneAreaDeleteBlockerAsync(row, academicYearId));
		await zoneAreaRepository.DeleteAsync(row, autoSave: true);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_ZoneAreaConfiguration.View)]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_ZoneAreaConfiguration.Delete)]
	public async Task<TransportSettingsDeletionReviewDto> ReviewZoneAreaDeletionAsync(Guid zoneAreaId, Guid academicYearId)
	{
		await academicScope.EnsureAsync(academicYearId, nameof(ReviewZoneAreaDeletionAsync), writing: true);
		var row = await GetZoneAreaForYearAsync(zoneAreaId, academicYearId);
		var blocker = await ZoneAreaDeleteBlockerAsync(row, academicYearId);
		return new(new(row.Id, "zone-area", row.Name, "Zone/Area", row.ConcurrencyStamp),
			blocker == null, blocker == null ? null : messages[blocker].Value, [], []);
	}

	private async Task<string?> ZoneAreaDeleteBlockerAsync(TransportZoneArea row, Guid academicYearId)
	{
		var mediumIds = await academicScope.GetMediumIdsAsync(academicYearId);
		using var history = softDeleteFilter.Disable();
		var query = (await stops.GetQueryableAsync()).Where(stop => stop.ZoneId != null &&
			(stop.AcademicYearId == academicYearId || !stop.AcademicYearId.HasValue && Enumerable.Contains(mediumIds, stop.AcademicMediumId)));
		var names = row.AssignedNames().Select(NormalizeName).ToHashSet(StringComparer.Ordinal);
		var recorded = await AsyncExecuter.ToListAsync(query.Select(stop => stop.ZoneId!).Distinct());
		return recorded.Any(value => names.Contains(NormalizeName(value)) || Guid.TryParse(value, out var id) && id == row.Id)
			? TransportErrorCodes.ZoneAreaInUse : null;
	}

	public async Task<PagedResultDto<TransportFeeRunDto>> GetRunsAsync(TransportFeeRunListRequestDto input)
	{
		await EnsureCanUseMediumAsync(input.AcademicMediumId, nameof(GetRunsAsync));
		var query = await feeRunRepository.GetQueryableAsync();
		query = query.Where(run => run.AcademicMediumId == input.AcademicMediumId);

		if (input.AcademicYearId.HasValue)
		{
			query = query.Where(run => run.AcademicYearId == input.AcademicYearId.Value);
		}

		if (input.Status.HasValue)
		{
			query = query.Where(run => run.Status == input.Status.Value);
		}

		if (input.PeriodFrom.HasValue)
		{
			query = query.Where(run => run.PeriodFrom >= input.PeriodFrom.Value.Date);
		}

		if (input.PeriodTo.HasValue)
		{
			query = query.Where(run => run.PeriodTo <= input.PeriodTo.Value.Date);
		}

		var totalCount = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(
			query
				.OrderByDescending(run => run.CreationTime)
				.Skip(input.SkipCount)
				.Take(input.NormalizedPageSize));

		return new PagedResultDto<TransportFeeRunDto>(
			totalCount,
			await MapRunsAsync(rows, includeDues: false));
	}

	public async Task<TransportFeeRunDto> GetRunAsync(Guid runId, Guid academicMediumId)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(GetRunAsync));
		var run = await GetRunForMediumAsync(runId, academicMediumId);
		return (await MapRunsAsync([run], includeDues: true)).Single();
	}

	public async Task<PagedResultDto<TransportFeeDueDto>> GetDuesAsync(TransportFeeDueListRequestDto input)
	{
		await EnsureCanUseMediumAsync(input.AcademicMediumId, nameof(GetDuesAsync));
		var query = await feeDueRepository.GetQueryableAsync();
		query = ApplyDueFilters(query.Where(due => due.AcademicMediumId == input.AcademicMediumId), input);

		var totalCount = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(
			query
				.OrderByDescending(due => due.CreationTime)
				.Skip(input.SkipCount)
				.Take(input.NormalizedPageSize));

		return new PagedResultDto<TransportFeeDueDto>(totalCount, rows.Select(MapDue).ToList());
	}

	public async Task<PagedResultDto<TransportFeeDueDto>> GetMemberDuesAsync(Guid memberId, TransportMemberDueListRequestDto input)
	{
		await EnsureCanUseMediumAsync(input.AcademicMediumId, nameof(GetMemberDuesAsync));
		var member = await memberRepository.FindAsync(memberId);
		if (member == null || member.AcademicMediumId != input.AcademicMediumId)
		{
			throw new EntityNotFoundException(typeof(TransportMember), memberId);
		}

		var query = await feeDueRepository.GetQueryableAsync();
		query = query.Where(due => due.AcademicMediumId == input.AcademicMediumId && due.MemberId == memberId);
		var totalCount = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(
			query
				.OrderByDescending(due => due.PeriodFrom)
				.Skip(input.SkipCount)
				.Take(input.NormalizedPageSize));

		return new PagedResultDto<TransportFeeDueDto>(totalCount, rows.Select(MapDue).ToList());
	}

	private IQueryable<TransportFeeDue> ApplyDueFilters(IQueryable<TransportFeeDue> query, TransportFeeDueListRequestDto input)
	{
		if (input.AcademicYearId.HasValue)
		{
			query = query.Where(due => due.AcademicYearId == input.AcademicYearId.Value);
		}

		if (input.MemberType.HasValue)
		{
			query = query.Where(due => due.MemberType == input.MemberType.Value);
		}

		if (input.Status.HasValue)
		{
			query = query.Where(due => due.Status == input.Status.Value);
		}

		if (input.RouteId.HasValue)
		{
			query = query.Where(due => due.RouteId == input.RouteId.Value);
		}

		if (input.StopId.HasValue)
		{
			query = query.Where(due => due.StopId == input.StopId.Value);
		}

		if (input.RunId.HasValue)
		{
			query = query.Where(due => due.FeeRunId == input.RunId.Value);
		}

		return query;
	}

	private async Task<List<TransportFeeRunDto>> MapRunsAsync(List<TransportFeeRun> runs, bool includeDues)
	{
		if (runs.Count == 0)
		{
			return [];
		}

		var configurationIds = runs.Select(run => run.FeeConfigurationId).Distinct().ToList();
		var configurations = (await feeConfigurationRepository.GetListAsync(config => configurationIds.Contains(config.Id)))
			.ToDictionary(config => config.Id);
		var dueLookup = new Dictionary<Guid, List<TransportFeeDue>>();
		var legacyDueCategoryIds = new Dictionary<Guid, Guid>();

		if (includeDues)
		{
			var runIds = runs.Select(run => run.Id).ToList();
			var dues = await feeDueRepository.GetListAsync(due => runIds.Contains(due.FeeRunId));
			dueLookup = dues
				.GroupBy(due => due.FeeRunId)
				.ToDictionary(group => group.Key, group => group.OrderBy(due => due.MemberName).ToList());
		}
		else
		{
			var legacyRunIds = runs.Where(run => run.ChargeCategorySnapshotId == null && run.GeneratedDueCount > 0)
				.Select(run => run.Id).ToArray();
			if (legacyRunIds.Length > 0)
			{
				var pins = await AsyncExecuter.ToListAsync((await feeDueRepository.GetQueryableAsync())
					.Where(due => Enumerable.Contains(legacyRunIds, due.FeeRunId))
					.Select(due => new { due.FeeRunId, due.ChargeCategoryId }).Distinct());
				legacyDueCategoryIds = pins.GroupBy(pin => pin.FeeRunId)
					.ToDictionary(group => group.Key, group => group.First().ChargeCategoryId);
			}
		}

		return runs.Select(run =>
		{
			configurations.TryGetValue(run.FeeConfigurationId, out var configuration);
			dueLookup.TryGetValue(run.Id, out var dues);
			var historicalCategoryId = run.ChargeCategorySnapshotId ?? dues?.FirstOrDefault()?.ChargeCategoryId;
			if (!historicalCategoryId.HasValue && legacyDueCategoryIds.TryGetValue(run.Id, out var legacyCategoryId))
				historicalCategoryId = legacyCategoryId;
			return MapRun(run, configuration, dues ?? [], historicalCategoryId);
		}).ToList();
	}

	private async Task<TransportFeeRun> GetRunForMediumAsync(Guid runId, Guid academicMediumId)
	{
		var run = await feeRunRepository.FindAsync(runId);
		if (run == null || run.AcademicMediumId != academicMediumId)
		{
			throw new EntityNotFoundException(typeof(TransportFeeRun), runId);
		}

		return run;
	}

	private async Task<TransportZoneArea> GetZoneAreaForYearAsync(Guid zoneAreaId, Guid academicYearId)
	{
		var row = await zoneAreaRepository.FindAsync(zoneAreaId);
		if (row == null || row.AcademicYearId != academicYearId)
		{
			throw new EntityNotFoundException(typeof(TransportZoneArea), zoneAreaId);
		}

		return row;
	}

	private async Task EnsureZoneAreaNameUniqueAsync(Guid academicYearId, string name, Guid? excludingId = null)
	{
		var normalized = NormalizeName(name);
		var rows = await zoneAreaRepository.GetListAsync(row =>
			row.AcademicYearId == academicYearId &&
			(!excludingId.HasValue || row.Id != excludingId.Value));
		if (rows.Any(row => NormalizeName(row.Name) == normalized))
		{
			throw new BusinessException(TransportErrorCodes.ZoneAreaAlreadyExists)
				.WithData("Name", name);
		}
	}

	private async Task EnsureCanUseMediumAsync(Guid academicMediumId, string operation)
	{
		await academicMediumRepository.GetAsync(academicMediumId);
		await studentScopeAccessService.EnsureCanAccessMediumAsync(academicMediumId, operation);
	}

	private static TransportZoneAreaDto MapZoneArea(TransportZoneArea row) => new()
	{
		Id = row.Id,
		AcademicMediumId = row.AcademicMediumId,
		AcademicYearId = row.AcademicYearId ?? Guid.Empty,
		Name = row.Name,
		ZoneName = row.Name,
		Description = row.Description,
		IsActive = row.IsActive,
		CreationTime = row.CreationTime,
		CreatorId = row.CreatorId,
		LastModificationTime = row.LastModificationTime,
		LastModifierId = row.LastModifierId
	};

	private static TransportFeeConfigurationDto MapConfiguration(
		TransportFeeConfiguration configuration, Guid chargeCategoryId) => new()
	{
		Id = configuration.Id,
		AcademicMediumId = configuration.AcademicMediumId,
		ModelType = configuration.ModelType,
		Model = ToModelWireValue(configuration.ModelType),
		FeeModelType = ToModelWireValue(configuration.ModelType),
		FeeFrequency = configuration.FeeFrequency,
		Frequency = configuration.FeeFrequency.ToString(),
		RatePerKm = configuration.RatePerKm,
		ChargeCategoryId = chargeCategoryId,
		EffectiveFrom = configuration.EffectiveFrom,
		IsActive = configuration.IsActive,
		Remarks = configuration.Remarks,
		CreationTime = configuration.CreationTime,
		CreatorId = configuration.CreatorId,
		LastModificationTime = configuration.LastModificationTime,
		LastModifierId = configuration.LastModifierId
	};

	private static TransportFeeRunDto MapRun(TransportFeeRun run, TransportFeeConfiguration? configuration,
		List<TransportFeeDue> dues, Guid? historicalCategoryId) => new()
	{
		Id = run.Id,
		AcademicMediumId = run.AcademicMediumId,
		AcademicYearId = run.AcademicYearId,
		FeeConfigurationId = run.FeeConfigurationId,
		Status = run.Status,
		StatusName = run.Status.ToString(),
		PeriodFrom = run.PeriodFrom,
		PeriodTo = run.PeriodTo,
		DueDate = run.DueDate,
		GeneratedDueCount = run.GeneratedDueCount,
		StudentDueCount = run.StudentDueCount,
		EmployeeDueCount = run.EmployeeDueCount,
		TotalAmount = run.TotalAmount,
		FinancePostedAt = run.FinancePostedAt,
		FinanceChargeRequestCount = run.FinanceChargeRequestCount,
		Remarks = run.Remarks,
		Configuration = configuration == null ? null : MapConfiguration(configuration,
			chargeCategoryId: historicalCategoryId ?? configuration.ChargeCategoryAt(run.CreationTime)),
		Dues = dues.Select(MapDue).ToList(),
		CreationTime = run.CreationTime,
		CreatorId = run.CreatorId,
		LastModificationTime = run.LastModificationTime,
		LastModifierId = run.LastModifierId
	};

	private static TransportFeeDueDto MapDue(TransportFeeDue due) => new()
	{
		Id = due.Id,
		AcademicMediumId = due.AcademicMediumId,
		AcademicYearId = due.AcademicYearId,
		FeeRunId = due.FeeRunId,
		FeeConfigurationId = due.FeeConfigurationId,
		ChargeCategoryId = due.ChargeCategoryId,
		MemberId = due.MemberId,
		MemberType = due.MemberType,
		StudentId = due.StudentId,
		EmployeeId = due.EmployeeId,
		AssignmentId = due.AssignmentId,
		RouteId = due.RouteId,
		StopId = due.StopId,
		FeeModelType = due.FeeModelType,
		FeeModelTypeName = due.FeeModelType.ToString(),
		FeeFrequency = due.FeeFrequency,
		Frequency = due.FeeFrequency.ToString(),
		PeriodFrom = due.PeriodFrom,
		PeriodTo = due.PeriodTo,
		DueDate = due.DueDate,
		Amount = due.Amount,
		Status = due.Status,
		StatusName = due.Status.ToString(),
		FinanceChargeRequestId = due.FinanceChargeRequestId,
		FinanceChargeLineId = due.FinanceChargeLineId,
		FinancePostedAt = due.FinancePostedAt,
		MemberName = due.MemberName,
		MemberCode = due.MemberCode,
		RouteName = due.RouteName,
		RouteCode = due.RouteCode,
		StopName = due.StopName,
		CreationTime = due.CreationTime,
		CreatorId = due.CreatorId,
		LastModificationTime = due.LastModificationTime,
		LastModifierId = due.LastModifierId
	};

	private static string ToModelWireValue(TransportFeeModelType modelType) =>
		modelType == TransportFeeModelType.DistanceBased ? "distance-based" : "stop-based";

	private static string NormalizeRequiredName(string? value, string message)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			throw new UserFriendlyException(message);
		}

		return string.Join(" ", value.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries));
	}

	private static string NormalizeName(string value) =>
		string.Join(" ", value.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
}
