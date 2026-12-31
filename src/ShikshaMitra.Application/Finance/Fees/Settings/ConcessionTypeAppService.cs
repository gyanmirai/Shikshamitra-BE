using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance;
using ShikshaMitra.Finance.Cache;
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.Finance.Fees.Concessions;
using ShikshaMitra.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Settings.ConcessionType;
using ShikshaMitra.Finance.Fees.Settings.ConcessionType.Dtos;
using ShikshaMitra.Finance.Fees.Settings.ConcessionTypes;
using ShikshaMitra.TenantSettings.AcademicYears;
using System;
using ShikshaMitra.Finance.Audit;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;
using Volo.Abp.AuditLogging;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Guids;
using Volo.Abp.Identity;
using Volo.Abp.Uow;

[Authorize]
[RemoteService(false)]
public partial class ConcessionTypeAppService(
	IRepository<ConcessionType, Guid> concessionTypeRepository,
	IRepository<AcademicYear, Guid> academicYearRepository,
	IRepository<ConcessionRequest, Guid> concessionRequestRepository,
	FinanceReferenceCacheService referenceCache,
	IGuidGenerator guidGenerator,
	IDataFilter<ISoftDelete> softDeleteFilter,
	IAuditLogRepository auditLogRepository,
	IAuditingManager auditingManager,
	IRepository<IdentityUser, Guid> userRepository,
	FinanceScopeAccessService financeScopeAccessService
) : ApplicationService, IConcessionTypeAppService
{
	private Task<FinanceAuditWriteResult> AuditSettingAsync(ConcessionType concessionType, string summary) =>
		LazyServiceProvider.LazyGetRequiredService<FinanceAuditWriter>().WriteAsync(concessionType.AcademicYearId,
			FinanceAuditEntityTypes.ConcessionType, concessionType.Id, concessionType.Name, FinanceAuditActions.Update, summary);

	private const int MaxPageSize = 1000;
	private const string ExistingUsesReasonField = "ExistingUsesChangeReason";

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_ConcessionType.Add)]
	[UnitOfWork(isTransactional: true)]
	public async Task CreateAsync(Guid academicYearId, ConcessionTypeRequest input)
	{
		var normalizedName = ConcessionTypeConsts.NormalizeNameKey(input.Name);
		var types = await concessionTypeRepository.GetQueryableAsync();
		var validation = await AsyncExecuter.ToListAsync(CreateNameValidationQuery(await academicYearRepository.GetQueryableAsync(),
			types, academicYearId, normalizedName));
		if (validation.Count == 0)
			throw new EntityNotFoundException(typeof(AcademicYear), academicYearId);
		if (validation[0])
			throw new BusinessException(ConcessionTypeErrorCodes.DuplicateName)
				.WithData("Name", ConcessionTypeConsts.NormalizeDisplayName(input.Name));

		var concessionType = new ConcessionType(
			guidGenerator.Create(),
			CurrentTenant.Id,
			academicYearId,
			input.Name,
			input.Description);

		AddDocuments(concessionType, input.Documents);
		await concessionTypeRepository.InsertAsync(concessionType);
		await AuditSettingAsync(concessionType, "Concession type created.");
		// Save the type, document graph and finance audit event together before extending ABP history.
		await CurrentUnitOfWork!.SaveChangesAsync();
		RecordDocumentChanges(concessionType, input.Documents
			.OrderBy(document => ConcessionTypeConsts.NormalizeNameKey(document.DocumentName), StringComparer.Ordinal)
			.Select((document, index) => new EntityPropertyChangeInfo
			{
				PropertyName = $"Document {index + 1}",
				PropertyTypeFullName = typeof(string).FullName!,
				NewValue = FormatDocumentDefinition(document.DocumentName, document.MaxFileSizeBytes,
					document.IsRequired, document.AcceptedFormats)
			}).ToList(), EntityChangeType.Created);
		await referenceCache.InvalidateConcessionTypesAsync();
	}

	private static IQueryable<bool> CreateNameValidationQuery(IQueryable<AcademicYear> years, IQueryable<ConcessionType> types,
		Guid academicYearId, string normalizedName) => years.Where(year => year.Id == academicYearId)
		.Select(year => types.Any(type => type.AcademicYearId == year.Id && type.NormalizedName == normalizedName)).Take(1);

	public static ValueTask PrepareCreatePlanAsync(IQueryable<AcademicYear> years, IQueryable<ConcessionType> types,
		CancellationToken token) => FeeSettingsQueryPreparation.PrepareAsync(CreateNameValidationQuery(years, types, Guid.Empty, string.Empty), token);

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_ConcessionType.View)]
	public async Task<PagedResultDto<ConcessionTypeResponse>> GetListAsync(
		Guid academicYearId,
		int skipCount = 0,
		int maxResultCount = 10,
		string? searchTerm = null,
		bool includeInactive = false,
		bool? isActive = null, string? filters = null)
	{
		var tableQuery = ListFilter.Parse(filters);
		if (academicYearId == Guid.Empty || skipCount < 0 || maxResultCount is < 1 or > MaxPageSize)
			throw new BusinessException("Finance:ConcessionType:InvalidPaging");
		var query = await concessionTypeRepository.GetQueryableAsync();
		query = query.Where(x => x.AcademicYearId == academicYearId);

		if (isActive.HasValue)
		{
			query = query.Where(x => x.IsActive == isActive.Value);
		}
		else if (!includeInactive)
		{
			query = query.Where(x => x.IsActive);
		}

		if (!string.IsNullOrWhiteSpace(searchTerm))
		{
			var normalizedSearch = ConcessionTypeConsts.NormalizeNameKey(searchTerm);
			query = query.Where(x => x.NormalizedName.Contains(normalizedSearch));
		}

		query = await ApplyListFiltersAsync(query, tableQuery);
		var totalCount = await AsyncExecuter.CountAsync(query);
		var result = await AsyncExecuter.ToListAsync(ListPage(query, skipCount, maxResultCount));
		var usage = await GetListUsageAsync(result.Select(x => x.Id));
		foreach (var item in result)
		{
			item.IsUsedInDownstream = usage.ContainsKey(item.Id);
			item.OpenRequestCount = item.IsActive ? usage.GetValueOrDefault(item.Id) : 0;
		}
		return new PagedResultDto<ConcessionTypeResponse>(totalCount, result);
	}

	private static IQueryable<ConcessionTypeResponse> ListPage(IQueryable<ConcessionType> query, int skipCount, int maxResultCount) =>
		query.OrderBy(x => x.Name).ThenBy(x => x.Id)
			.Skip(Math.Max(0, skipCount)).Take(Math.Clamp(maxResultCount, 1, MaxPageSize))
			.Select(concessionType => new ConcessionTypeResponse
			{
				Id = concessionType.Id, Name = concessionType.Name, Description = concessionType.Description,
				IsActive = concessionType.IsActive, DeactivationReason = concessionType.DeactivationReason,
				IsDocumentRequired = concessionType.ConcessionTypeDocuments.Any(document => document.IsRequired),
				ConcurrencyStamp = concessionType.ConcurrencyStamp,
				Documents = concessionType.ConcessionTypeDocuments.Select(document => new ConcessionTypeDocumentDto
				{
					Id = document.Id, DocumentName = document.DocumentName, MaxFileSizeBytes = document.MaxFileSizeBytes,
					IsRequired = document.IsRequired,
					AcceptedFormats = document.AcceptedFormats.Select(format => format.DocumentType).ToList()
				}).ToList()
			});

	public static async Task PrepareListPlansAsync(IQueryable<ConcessionType> types, IQueryable<ConcessionRequest> requests,
		CancellationToken token)
	{
		var academicYearId = Guid.Empty;
		await FeeSettingsQueryPreparation.PrepareAsync(ListPage(types.Where(x => x.AcademicYearId == academicYearId), 0, 10), token);
		await FeeSettingsQueryPreparation.PrepareAsync(ListUsage(requests, [Guid.Empty], false), token);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_ConcessionType.View)]
	public async Task<ConcessionTypeResponse> GetAsync(Guid id)
	{
		var concessionType = await concessionTypeRepository.GetAsync(id);
		var isUsed = await IsUsedAsync(id);
		var response = MapResponse(concessionType, isUsed);
		if (isUsed && CurrentUser.Id.HasValue &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.Edit))
		{
			var scopedRequests = await GetScopedVersionUsesAsync(concessionType);
			var counts = await AsyncExecuter.ToListAsync(scopedRequests.GroupBy(x => x.Status == ConcessionRequestStatus.Draft)
				.Select(group => new { IsDraft = group.Key, Count = group.Count() }));
			response.EligibleDraftRequestCount = counts.SingleOrDefault(x => x.IsDraft)?.Count ?? 0;
			response.EligibleHistoricalRequestCount = counts.SingleOrDefault(x => !x.IsDraft)?.Count ?? 0;
		}
		return response;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_ConcessionType.View)]
	public async Task<PagedResultDto<ConcessionTypeVersionHistoryItemDto>> GetVersionHistoryAsync(
		Guid id,
		int skipCount = 0,
		int maxResultCount = 50)
	{
		var concessionType = await AsyncExecuter.FirstOrDefaultAsync((await concessionTypeRepository.GetQueryableAsync())
			.Where(type => type.Id == id)
			.Select(type => new { type.Id, type.CreationTime, type.CreatorId }))
			?? throw new EntityNotFoundException(typeof(ConcessionType), id);
		var entityTypeName = typeof(ConcessionType).FullName!;
		var entityId = id.ToString();
		// Read the bounded change metadata directly from the tenant-filtered audit query.
		// This avoids loading the underlying audit log and full identity aggregates.
		var auditQuery = (await auditLogRepository.GetQueryableAsync())
			.SelectMany(log => log.EntityChanges, (log, change) => new { log.UserId, Change = change })
			.Where(row => row.Change.EntityId == entityId && row.Change.EntityTypeFullName.Contains(entityTypeName));
		var changes = await AsyncExecuter.ToListAsync(auditQuery
			.OrderBy(row => row.Change.ChangeTime).ThenBy(row => row.Change.Id).Take(MaxPageSize)
			.Select(row => new { row.Change.Id, row.Change.ChangeType, row.Change.ChangeTime, ActorId = row.UserId }));

		var history = changes.Select((change, index) => new ConcessionTypeVersionHistoryItemDto
		{
			Id = change.Id,
			VersionNumber = index + 1,
			ChangeAction = change.ChangeType.ToString().ToLowerInvariant(),
			ChangeTime = change.ChangeTime,
			ActorId = change.ActorId
		}).ToList();

		var hasCreation = history.Any(item => item.ChangeAction == "created");
		if (!hasCreation)
		{
			history.Insert(0, new ConcessionTypeVersionHistoryItemDto
			{
				Id = concessionType.Id,
				VersionNumber = 1,
				ChangeAction = "created",
				ChangeTime = concessionType.CreationTime,
				ActorId = concessionType.CreatorId
			});
			for (var index = 1; index < history.Count; index++)
			{
				history[index].VersionNumber = index + 1;
			}
		}

		var page = history.OrderByDescending(item => item.VersionNumber)
			.Skip(Math.Max(0, skipCount)).Take(Math.Clamp(maxResultCount, 1, 100)).ToList();
		var changeIds = page.Where(item => hasCreation || item.VersionNumber != 1).Select(item => item.Id).ToArray();
		if (changeIds.Length > 0)
		{
			var fields = await AsyncExecuter.ToListAsync(auditQuery.Where(row => Enumerable.Contains(changeIds, row.Change.Id))
				.SelectMany(row => row.Change.PropertyChanges, (row, field) => new
				{
					ChangeId = row.Change.Id, field.Id, field.PropertyName, field.OriginalValue, field.NewValue
				}).OrderBy(field => field.Id));
			var fieldsByChange = fields.ToLookup(field => field.ChangeId);
			foreach (var item in page)
			{
				var propertyChanges = fieldsByChange[item.Id];
				item.ChangeReason = propertyChanges.FirstOrDefault(field => field.PropertyName == ExistingUsesReasonField)?.NewValue;
				item.ChangedFields = propertyChanges.Where(field => IsVisibleHistoryField(field.PropertyName))
					.Select(field => new ConcessionTypeVersionFieldChangeDto
					{
						FieldName = field.PropertyName,
						OriginalValue = FormatHistoryValue(field.PropertyName, field.OriginalValue),
						NewValue = FormatHistoryValue(field.PropertyName, field.NewValue)
					}).ToList();
			}
		}

		var actorIds = page.Where(item => item.ActorId.HasValue && item.ActorId != Guid.Empty)
			.Select(item => item.ActorId!.Value).Distinct().ToArray();
		if (actorIds.Length > 0)
		{
			var users = await AsyncExecuter.ToListAsync((await userRepository.GetQueryableAsync())
				.Where(user => Enumerable.Contains(actorIds, user.Id)).Select(user => new { user.Id, user.Name, user.UserName }));
			var actorNames = users.ToDictionary(user => user.Id, user => string.IsNullOrWhiteSpace(user.Name) ? user.UserName : user.Name);
			foreach (var item in page)
				item.ActorName = item.ActorId.HasValue ? actorNames.GetValueOrDefault(item.ActorId.Value) : null;
		}
		return new PagedResultDto<ConcessionTypeVersionHistoryItemDto>(history.Count, page);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_ConcessionType.View)]
	public Task<ConcessionTypeDocumentDefaultsResponse> GetDocumentDefaultsAsync() =>
		Task.FromResult(new ConcessionTypeDocumentDefaultsResponse
		{
			DefaultMaxFileSizeBytes = ConcessionTypeConsts.DefaultMaxFileSizeBytes,
			AbsoluteMaxFileSizeBytes = ConcessionTypeConsts.AbsoluteMaxFileSizeBytes,
			DefaultAcceptedFormats = ConcessionTypeConsts.DefaultAcceptedFormats.ToList(),
			AllowedFormats = Enum.GetValues<ShikshaMitra.Common.DocumentType>().ToList()
		});

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_ConcessionType.Edit)]
	[UnitOfWork(isTransactional: true)]
	public async Task UpdateAsync(Guid id, ConcessionTypeRequest input)
	{
		var concessionType = await concessionTypeRepository.GetAsync(id);
		EnsureConcurrency(concessionType, input.ConcurrencyStamp);
		await EnsureNameIsUniqueAsync(concessionType.AcademicYearId, input.Name, id);

		var isUsed = await IsUsedAsync(id);
		var changeReason = input.ExistingUsesChangeReason?.Trim();
		List<ConcessionRequest> existingUses = input.UpdateExistingUses
			? await ConfirmExistingUsesAsync(concessionType, input, changeReason) : [];
		var documentsChanged = DocumentDefinitionsChanged(concessionType, input.Documents);
		if (isUsed && documentsChanged)
		{
			throw new BusinessException(ConcessionTypeErrorCodes.DocumentDefinitionsLocked);
		}

		var previousName = concessionType.Name;
		var previousDescription = concessionType.Description;
		concessionType.Update(input.Name, input.Description);
		var requestUpdates = existingUses.Where(request =>
			(request.ConcessionTypeDisplayName ?? request.ConcessionTypeNameSnapshot ??
				concessionType.OriginalRequestName ?? previousName) != concessionType.Name).ToList();
		if (!documentsChanged && previousName == concessionType.Name &&
			previousDescription == concessionType.Description && requestUpdates.Count == 0)
			return;
		var documentChanges = documentsChanged
			? GetDocumentChanges(concessionType, input.Documents)
			: [];
		if (documentsChanged)
		{
			concessionType.ReplaceDocuments(input.Documents.Select(ToDocumentTuple).ToList());
		}
		foreach (var request in requestUpdates)
			request.DisplayRevisedConcessionTypeName(concessionType.Name);
		if (requestUpdates.Count > 0)
		{
			await concessionRequestRepository.UpdateManyAsync(requestUpdates);
			documentChanges.Add(new EntityPropertyChangeInfo
			{
				PropertyName = ExistingUsesReasonField,
				PropertyTypeFullName = typeof(string).FullName!,
				NewValue = changeReason
			});
		}

		await concessionTypeRepository.UpdateAsync(concessionType);
		await AuditSettingAsync(concessionType, "Concession type updated.");
		await CurrentUnitOfWork!.SaveChangesAsync();
		RecordDocumentChanges(concessionType, documentChanges);
		await referenceCache.InvalidateConcessionTypesAsync();
	}

	private async Task<List<ConcessionRequest>> ConfirmExistingUsesAsync(
		ConcessionType type, ConcessionTypeRequest input, string? reason)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.Edit);
		if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
			throw new UserFriendlyException("Enter a reason of up to 500 characters to update existing requests.");
		var uses = await AsyncExecuter.ToListAsync(await GetScopedVersionUsesAsync(type));
		var draftCount = uses.Count(request => request.Status == ConcessionRequestStatus.Draft);
		if (string.IsNullOrWhiteSpace(input.ConcurrencyStamp) || uses.Count == 0 || draftCount != input.ExpectedDraftRequestCount ||
			uses.Count - draftCount != input.ExpectedHistoricalRequestCount)
			throw new UserFriendlyException("Eligible requests changed. Reopen the editor and review usage again.");
		return uses;
	}

	private async Task<IQueryable<ConcessionRequest>> GetScopedVersionUsesAsync(ConcessionType type)
	{
		var scopedStudents = await financeScopeAccessService.GetScopedStudentIdsQueryAsync();
		return (await concessionRequestRepository.GetQueryableAsync()).Where(request =>
			request.ConcessionTypeId == type.Id && request.AcademicYearId == type.AcademicYearId &&
			scopedStudents.Contains(request.StudentId));
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_ConcessionType.ChangeStatus)]
	public async Task<ConcessionTypeResponse> UpdateStatusAsync(
		Guid id,
		ConcessionTypeStatusUpdateRequest input)
	{
		var concessionType = await concessionTypeRepository.GetAsync(id);
		EnsureConcurrency(concessionType, input.ConcurrencyStamp);

		if (input.IsActive)
		{
			concessionType.Activate();
		}
		else
		{
			concessionType.Deactivate(input.DeactivationReason ?? string.Empty);
		}

		await concessionTypeRepository.UpdateAsync(concessionType);
		await AuditSettingAsync(concessionType, "Concession type status changed.");
		await CurrentUnitOfWork!.SaveChangesAsync();
		await referenceCache.InvalidateConcessionTypesAsync();
		var isUsed = await IsUsedAsync(id);
		return MapResponse(concessionType, isUsed);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_ConcessionType.Delete)]
	[UnitOfWork]
	public async Task DeleteAsync(Guid id)
	{
		var concessionType = await concessionTypeRepository.GetAsync(id);
		if (concessionType.IsActive)
		{
			throw new BusinessException(ConcessionTypeErrorCodes.ActiveCannotBeDeleted)
				.WithData("Name", concessionType.Name);
		}
		if (await IsUsedAsync(id))
		{
			throw new BusinessException(ConcessionTypeErrorCodes.CannotDeleteInUse);
		}

		await concessionTypeRepository.DeleteAsync(concessionType);
		await AuditSettingAsync(concessionType, "Concession type deleted.");
		await CurrentUnitOfWork!.SaveChangesAsync();
		await referenceCache.InvalidateConcessionTypesAsync();
	}

	private async Task EnsureNameIsUniqueAsync(Guid academicYearId, string name, Guid? excludingId = null)
	{
		var normalizedName = ConcessionTypeConsts.NormalizeNameKey(name);
		var exists = await concessionTypeRepository.AnyAsync(x =>
			x.AcademicYearId == academicYearId &&
			x.NormalizedName == normalizedName &&
			(!excludingId.HasValue || x.Id != excludingId.Value));
		if (exists)
		{
			throw new BusinessException(ConcessionTypeErrorCodes.DuplicateName)
				.WithData("Name", ConcessionTypeConsts.NormalizeDisplayName(name));
		}
	}

	// Historical requests keep the type in use, while the open count uses the
	// original soft-delete filter and includes only draft/pending requests.
	private async Task<Dictionary<Guid, int>> GetListUsageAsync(IEnumerable<Guid> concessionTypeIds)
	{
		var ids = concessionTypeIds.Distinct().ToArray();
		if (ids.Length == 0) return [];

		var includeDeleted = !softDeleteFilter.IsEnabled;
		using var historical = softDeleteFilter.Disable();
		var requests = await concessionRequestRepository.GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(ListUsage(requests, ids, includeDeleted));
		return rows.ToDictionary(x => x.Id, x => x.OpenCount);
	}

	private sealed record ListUsageRow(Guid Id, int OpenCount);

	private static IQueryable<ListUsageRow> ListUsage(IQueryable<ConcessionRequest> requests, Guid[] ids, bool includeDeleted) =>
		requests
			.Where(x => Enumerable.Contains(ids, x.ConcessionTypeId))
			.GroupBy(x => x.ConcessionTypeId)
			.Select(group => new ListUsageRow(group.Key, group.Count(x => (includeDeleted || !x.IsDeleted) &&
				(x.Status == ConcessionRequestStatus.Draft || x.Status == ConcessionRequestStatus.Pending))));

	private async Task<bool> IsUsedAsync(Guid concessionTypeId)
	{
		using var _ = softDeleteFilter.Disable();
		return await concessionRequestRepository.AnyAsync(x => x.ConcessionTypeId == concessionTypeId);
	}

	private static void AddDocuments(ConcessionType concessionType, IEnumerable<ConcessionTypeDocumentDto> documents)
	{
		foreach (var document in documents)
		{
			concessionType.AddDocument(
				document.DocumentName,
				document.MaxFileSizeBytes,
				document.AcceptedFormats,
				document.IsRequired);
		}
	}

	private static (
		string DocumentName,
		long DocumentSize,
		List<ShikshaMitra.Common.DocumentType> AcceptedFormats,
		bool IsRequired) ToDocumentTuple(ConcessionTypeDocumentDto document) =>
		(document.DocumentName, document.MaxFileSizeBytes, document.AcceptedFormats, document.IsRequired);

	private static bool DocumentDefinitionsChanged(
		ConcessionType concessionType,
		IEnumerable<ConcessionTypeDocumentDto> incomingDocuments)
	{
		var current = concessionType.ConcessionTypeDocuments
			.Select(document => DocumentDefinitionKey(
				document.DocumentName,
				document.MaxFileSizeBytes,
				document.IsRequired,
				document.AcceptedFormats.Select(format => format.DocumentType)))
			.OrderBy(value => value, StringComparer.Ordinal)
			.ToList();
		var incoming = incomingDocuments
			.Select(document => DocumentDefinitionKey(
				document.DocumentName,
				document.MaxFileSizeBytes,
				document.IsRequired,
				document.AcceptedFormats))
			.OrderBy(value => value, StringComparer.Ordinal)
			.ToList();
		return !current.SequenceEqual(incoming, StringComparer.Ordinal);
	}

	private static string DocumentDefinitionKey(
		string name,
		long size,
		bool isRequired,
		IEnumerable<ShikshaMitra.Common.DocumentType> formats) =>
		$"{ConcessionTypeConsts.NormalizeNameKey(name)}|{size}|{isRequired}|{string.Join(',', formats.Order())}";

	private static List<EntityPropertyChangeInfo> GetDocumentChanges(
		ConcessionType concessionType,
		IEnumerable<ConcessionTypeDocumentDto> incomingDocuments)
	{
		var before = concessionType.ConcessionTypeDocuments.ToDictionary(
			document => ConcessionTypeConsts.NormalizeNameKey(document.DocumentName),
			document => FormatDocumentDefinition(document.DocumentName, document.MaxFileSizeBytes,
				document.IsRequired, document.AcceptedFormats.Select(format => format.DocumentType)));
		var after = incomingDocuments.ToDictionary(
			document => ConcessionTypeConsts.NormalizeNameKey(document.DocumentName),
			document => FormatDocumentDefinition(document.DocumentName, document.MaxFileSizeBytes,
				document.IsRequired, document.AcceptedFormats));

		return before.Keys.Union(after.Keys).Order(StringComparer.Ordinal)
			.Select((key, index) => new { Key = key, Index = index })
			.Where(item => before.GetValueOrDefault(item.Key) != after.GetValueOrDefault(item.Key))
			.Select(item => new EntityPropertyChangeInfo
			{
				PropertyName = $"Document {item.Index + 1}",
				PropertyTypeFullName = typeof(string).FullName!,
				OriginalValue = before.GetValueOrDefault(item.Key),
				NewValue = after.GetValueOrDefault(item.Key)
			}).ToList();
	}

	private static string FormatDocumentDefinition(
		string name,
		long maxFileSizeBytes,
		bool isRequired,
		IEnumerable<ShikshaMitra.Common.DocumentType> acceptedFormats) =>
		$"{name.Trim()} · Max file size: {maxFileSizeBytes} bytes · " +
		$"Accepted formats: {string.Join(", ", acceptedFormats.Order())} · " +
		$"{(isRequired ? "Mandatory" : "Optional")}";

	private void RecordDocumentChanges(
		ConcessionType concessionType,
		List<EntityPropertyChangeInfo> documentChanges,
		EntityChangeType changeType = EntityChangeType.Updated)
	{
		if (documentChanges.Count == 0 || auditingManager.Current?.Log is not { } auditLog)
			return;

		// ABP audits document children separately; attach their readable diff to the
		// parent event consumed by the Concession Type version-history endpoint.
		var entityChange = auditLog.EntityChanges.LastOrDefault(change =>
			change.EntityTypeFullName == typeof(ConcessionType).FullName &&
			change.EntityId == concessionType.Id.ToString() &&
			change.ChangeType == changeType);
		if (entityChange is null)
		{
			entityChange = new EntityChangeInfo
			{
				EntityTypeFullName = typeof(ConcessionType).FullName,
				EntityId = concessionType.Id.ToString(),
				EntityTenantId = concessionType.TenantId,
				ChangeTime = DateTime.UtcNow,
				ChangeType = changeType,
				PropertyChanges = []
			};
			auditLog.EntityChanges.Add(entityChange);
		}

		entityChange.PropertyChanges.AddRange(documentChanges);
	}

	private static ConcessionTypeResponse MapResponse(ConcessionType concessionType, bool isUsed, int openRequestCount = 0) => new()
	{
		Id = concessionType.Id,
		Name = concessionType.Name,
		Description = concessionType.Description,
		IsActive = concessionType.IsActive,
		DeactivationReason = concessionType.DeactivationReason,
		IsUsedInDownstream = isUsed,
		OpenRequestCount = openRequestCount,
		IsDocumentRequired = concessionType.ConcessionTypeDocuments.Any(document => document.IsRequired),
		ConcurrencyStamp = concessionType.ConcurrencyStamp,
		Documents = concessionType.ConcessionTypeDocuments.Select(document => new ConcessionTypeDocumentDto
		{
			Id = document.Id,
			DocumentName = document.DocumentName,
			MaxFileSizeBytes = document.MaxFileSizeBytes,
			IsRequired = document.IsRequired,
			AcceptedFormats = document.AcceptedFormats.Select(format => format.DocumentType).ToList()
		}).ToList()
	};

	private static void EnsureConcurrency(ConcessionType concessionType, string? concurrencyStamp)
	{
		if (!string.IsNullOrWhiteSpace(concurrencyStamp) &&
			!string.Equals(concessionType.ConcurrencyStamp, concurrencyStamp, StringComparison.Ordinal))
		{
			throw new AbpDbConcurrencyException(
				$"Concession Type {concessionType.Id} was modified by another user.");
		}
	}

	private static bool IsVisibleHistoryField(string propertyName) => propertyName is
		nameof(ConcessionType.Name) or
		nameof(ConcessionType.Description) or
		nameof(ConcessionType.IsActive) or
		nameof(ConcessionType.DeactivationReason) or
		nameof(ConcessionType.DiscountType) ||
		propertyName.StartsWith("Document ", StringComparison.Ordinal);

	private static string? FormatHistoryValue(string propertyName, string? value)
	{
		if (propertyName != nameof(ConcessionType.DiscountType) || string.IsNullOrWhiteSpace(value))
			return value;

		var normalized = value.Trim().Trim('"');
		if (string.Equals(normalized, "null", StringComparison.OrdinalIgnoreCase))
			return null;
		if (int.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) &&
			Enum.IsDefined(typeof(AmountType), number))
			return ((AmountType)number).ToString();

		return Enum.TryParse<AmountType>(normalized, true, out var amountType) &&
			Enum.IsDefined(amountType)
			? amountType.ToString()
			: value;
	}
}
