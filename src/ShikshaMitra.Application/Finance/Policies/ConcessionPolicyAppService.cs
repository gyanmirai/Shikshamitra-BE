using ShikshaMitra.Finance;
using System;
using ShikshaMitra.Finance.Audit;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Concessions;
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using Volo.Abp;
using Volo.Abp.Uow;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;

namespace ShikshaMitra.Domain.Finance.Policies;

[RemoteService(false)]
[Authorize]
public class ConcessionPolicyAppService(
	IRepository<ConcessionPolicy, Guid> repository,
	IRepository<FinancePolicyVersion, Guid> versionRepository,
	IRepository<ConcessionRequest, Guid> concessionRequestRepository,
	IRepository<IdentityUser, Guid> userRepository,
	ConcessionPolicyCalculationService calculationService)
	: ApplicationService, IConcessionPolicyAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_ConcessionPolicy.View)]
	public async Task<PagedResultDto<ConcessionPolicyDto>> GetListAsync(ConcessionPolicyListRequestDto input)
	{
		using var tracking = repository.DisableTracking();
		var query = ForAcademicYear(await repository.GetQueryableAsync(), input.AcademicYearId);
		if (!string.IsNullOrWhiteSpace(input.Status))
		{
			var status = ParseListStatus(input.Status);
			query = query.Where(x => x.Status == status);
		}
		else if (!input.IncludeArchived)
		{
			query = query.Where(x => x.Status != ConcessionPolicyStatus.Archived);
		}
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToLower();
			query = query.Where(x => x.PolicyName.ToLower().Contains(search) || x.PolicyCode.ToLower().Contains(search));
		}
		if (!string.IsNullOrWhiteSpace(input.PolicyNameFilter))
		{
			var name = input.PolicyNameFilter.Trim().ToLower();
			query = input.PolicyNameOperator?.ToLowerInvariant() switch
			{
				"equals" => query.Where(x => x.PolicyName.ToLower() == name),
				"startswith" => query.Where(x => x.PolicyName.ToLower().StartsWith(name)),
				"endswith" => query.Where(x => x.PolicyName.ToLower().EndsWith(name)),
				_ => query.Where(x => x.PolicyName.ToLower().Contains(name))
			};
		}
		if (!string.IsNullOrWhiteSpace(input.ValueSource))
		{
			var valueSource = ConcessionPolicyMapping.ParseValueSource(input.ValueSource);
			query = query.Where(x => x.ValueSource == valueSource);
		}
		if (!string.IsNullOrWhiteSpace(input.CalculationMethod))
		{
			var method = ConcessionPolicyMapping.ParseCalculationMethod(input.CalculationMethod);
			query = query.Where(x => x.CalculationMethod == method);
		}
		if (!string.IsNullOrWhiteSpace(input.ApplyOn))
		{
			var applyOn = ConcessionPolicyMapping.ParseApplyOn(input.ApplyOn);
			query = query.Where(x => x.ApplyOn == applyOn);
		}
		if (input.LimitOperator is not null && input.LimitValue.HasValue)
		{
			var limit = input.LimitValue.Value;
			var max = input.LimitMax ?? limit;
			// Match the numeric value shown in the table. Calculation Method identifies its unit.
			query = input.LimitOperator.ToLowerInvariant() switch
			{
				"equals" => query.Where(x => (x.CalculationMethod == ConcessionCalculationMethod.FullWaiver ? 100m :
					x.CalculationMethod == ConcessionCalculationMethod.Percentage ?
						(x.ValueSource == ConcessionValueSource.PolicyFixed ? x.PercentageValue : x.MaximumPercentage) :
						(x.ValueSource == ConcessionValueSource.PolicyFixed ? x.FixedAmount : x.MaximumFixedAmount)) == limit),
				"greaterthan" => query.Where(x => (x.CalculationMethod == ConcessionCalculationMethod.FullWaiver ? 100m :
					x.CalculationMethod == ConcessionCalculationMethod.Percentage ?
						(x.ValueSource == ConcessionValueSource.PolicyFixed ? x.PercentageValue : x.MaximumPercentage) :
						(x.ValueSource == ConcessionValueSource.PolicyFixed ? x.FixedAmount : x.MaximumFixedAmount)) > limit),
				"lessthan" => query.Where(x => (x.CalculationMethod == ConcessionCalculationMethod.FullWaiver ? 100m :
					x.CalculationMethod == ConcessionCalculationMethod.Percentage ?
						(x.ValueSource == ConcessionValueSource.PolicyFixed ? x.PercentageValue : x.MaximumPercentage) :
						(x.ValueSource == ConcessionValueSource.PolicyFixed ? x.FixedAmount : x.MaximumFixedAmount)) < limit),
				"between" => query.Where(x => (x.CalculationMethod == ConcessionCalculationMethod.FullWaiver ? 100m :
					x.CalculationMethod == ConcessionCalculationMethod.Percentage ?
						(x.ValueSource == ConcessionValueSource.PolicyFixed ? x.PercentageValue : x.MaximumPercentage) :
						(x.ValueSource == ConcessionValueSource.PolicyFixed ? x.FixedAmount : x.MaximumFixedAmount)) >= limit &&
					(x.CalculationMethod == ConcessionCalculationMethod.FullWaiver ? 100m :
						x.CalculationMethod == ConcessionCalculationMethod.Percentage ?
							(x.ValueSource == ConcessionValueSource.PolicyFixed ? x.PercentageValue : x.MaximumPercentage) :
							(x.ValueSource == ConcessionValueSource.PolicyFixed ? x.FixedAmount : x.MaximumFixedAmount)) <= max),
				_ => query
			};
		}
		if (input.UpdatedAtOperator is not null && input.UpdatedAt.HasValue && input.UpdatedAtEnd.HasValue)
		{
			var start = input.UpdatedAt.Value;
			var end = input.UpdatedAtEnd.Value;
			query = input.UpdatedAtOperator.ToLowerInvariant() switch
			{
				"equals" => query.Where(x => (x.LastModificationTime ?? x.CreationTime) >= start &&
					(x.LastModificationTime ?? x.CreationTime) < end),
				"after" => query.Where(x => (x.LastModificationTime ?? x.CreationTime) >= start),
				"before" => query.Where(x => (x.LastModificationTime ?? x.CreationTime) < end),
				_ => query
			};
		}

		var total = (await AsyncExecuter.ToListAsync(CountRows(query))).SingleOrDefault();
		if (total <= input.SkipCount)
			return new PagedResultDto<ConcessionPolicyDto>(total, []);
		var sortParts = input.Sorting?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
		var sortColumn = sortParts.Length > 0 ? sortParts[0].ToLowerInvariant() : string.Empty;
		var descending = sortParts.Length > 1 && sortParts[1].Equals("desc", StringComparison.OrdinalIgnoreCase);
		var sorted = sortColumn switch
		{
			"policyname" => descending ? query.OrderByDescending(x => x.PolicyName) : query.OrderBy(x => x.PolicyName),
			"valuesource" => descending
				? query.OrderByDescending(x => x.ValueSource == ConcessionValueSource.PolicyFixed)
				: query.OrderBy(x => x.ValueSource == ConcessionValueSource.PolicyFixed),
			"calculationmethod" => descending
				? query.OrderByDescending(x => x.CalculationMethod == ConcessionCalculationMethod.FixedAmount ? 0 :
					x.CalculationMethod == ConcessionCalculationMethod.FullWaiver ? 1 : 2)
				: query.OrderBy(x => x.CalculationMethod == ConcessionCalculationMethod.FixedAmount ? 0 :
					x.CalculationMethod == ConcessionCalculationMethod.FullWaiver ? 1 : 2),
			"policylimit" => descending
				? query.OrderByDescending(x => x.CalculationMethod == ConcessionCalculationMethod.FixedAmount)
					.ThenByDescending(x => (double?)(x.CalculationMethod == ConcessionCalculationMethod.FullWaiver ? 100m :
						x.CalculationMethod == ConcessionCalculationMethod.Percentage ?
							(x.ValueSource == ConcessionValueSource.PolicyFixed ? x.PercentageValue : x.MaximumPercentage) :
							(x.ValueSource == ConcessionValueSource.PolicyFixed ? x.FixedAmount : x.MaximumFixedAmount)))
				: query.OrderBy(x => x.CalculationMethod == ConcessionCalculationMethod.FixedAmount)
					.ThenBy(x => (double?)(x.CalculationMethod == ConcessionCalculationMethod.FullWaiver ? 100m :
						x.CalculationMethod == ConcessionCalculationMethod.Percentage ?
							(x.ValueSource == ConcessionValueSource.PolicyFixed ? x.PercentageValue : x.MaximumPercentage) :
							(x.ValueSource == ConcessionValueSource.PolicyFixed ? x.FixedAmount : x.MaximumFixedAmount))),
			"applyon" => descending
				? query.OrderByDescending(x => x.ApplyOn == ConcessionApplyOn.AllFees ? 0 :
					x.ApplyOn == ConcessionApplyOn.AllOutstanding ? 1 :
						x.ApplyOn == ConcessionApplyOn.CurrentInstallment ? 2 : 3)
				: query.OrderBy(x => x.ApplyOn == ConcessionApplyOn.AllFees ? 0 :
					x.ApplyOn == ConcessionApplyOn.AllOutstanding ? 1 :
						x.ApplyOn == ConcessionApplyOn.CurrentInstallment ? 2 : 3),
			"updatedat" => descending ? query.OrderByDescending(x => x.LastModificationTime ?? x.CreationTime) : query.OrderBy(x => x.LastModificationTime ?? x.CreationTime),
			"status" => descending
				? query.OrderByDescending(x => x.Status == ConcessionPolicyStatus.Active ? 0 :
					x.Status == ConcessionPolicyStatus.Archived ? 1 : 2)
				: query.OrderBy(x => x.Status == ConcessionPolicyStatus.Active ? 0 :
					x.Status == ConcessionPolicyStatus.Archived ? 1 : 2),
			_ => DefaultOrder(query)
		};
		var items = await ReadPoliciesAsync(Page(sorted, input.SkipCount, input.MaxResultCount <= 0 ? 50 : input.MaxResultCount));
		return new PagedResultDto<ConcessionPolicyDto>(total, items);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_ConcessionPolicy.View)]
	public async Task<ConcessionPolicyDto> GetAsync(Guid id)
	{
		using var tracking = repository.DisableTracking();
		var items = await ReadPoliciesAsync(ById(await repository.GetQueryableAsync(), id));
		return items.SingleOrDefault() ?? throw PolicyNotFound(id);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_ConcessionPolicy.View)]
	public async Task<ConcessionPolicyImpactDto> GetImpactAsync(Guid id)
	{
		var requests = await concessionRequestRepository.GetQueryableAsync();
		var row = await AsyncExecuter.SingleOrDefaultAsync((await repository.GetQueryableAsync())
			.Where(x => x.Id == id)
			.Select(x => new { x.Id, x.PolicyName, x.Status, x.Version,
				RequestCount = requests.Count(r => r.ConcessionPolicyId == x.Id) }));
		if (row == null) throw PolicyNotFound(id);
		return new ConcessionPolicyImpactDto
		{
			PolicyId = row.Id,
			PolicyName = row.PolicyName,
			Status = row.Status.ToString(),
			CurrentVersion = row.Version,
			AttachedFeeStructureCount = 0,
			StudentAssignmentCount = 0,
			ConcessionRequestCount = row.RequestCount,
			ChangeReasonRequired = row.Status == ConcessionPolicyStatus.Active,
		};
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_ConcessionPolicy.Add)]
	public async Task<ConcessionPolicyDto> CreateAsync(CreateUpdateConcessionPolicyDto input)
	{
		var code = string.IsNullOrWhiteSpace(input.PolicyCode)
			? $"CON-{Guid.NewGuid():N}"[..28].ToUpperInvariant()
			: input.PolicyCode.Trim().ToUpperInvariant();
		await EnsureUniqueAsync(input.AcademicYearId, input.PolicyName, code, null);
		var model = ConcessionPolicyMapping.ToUpdateModel(input, code);
		if (model.Status == ConcessionPolicyStatus.Active &&
			!await HasActiveDefaultAsync(input.AcademicYearId))
			model = model with { IsDefault = true };
		var entity = new ConcessionPolicy(
			GuidGenerator.Create(), CurrentTenant.Id, input.AcademicYearId,
			model);
		if (model.IsDefault)
			await ReplaceExistingDefaultAsync(input.AcademicYearId, null, input.PolicyName, input.ChangeReason);
		await repository.InsertAsync(entity);
		await WriteVersionAsync(entity, "created");
		return ConcessionPolicyMapping.ToDto(entity);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_ConcessionPolicy.Add)]
	public async Task<FinancePolicyVersionImpactDto> GetVersionImpactAsync(Guid id)
	{
		var entity = await GetRequiredReadAsync(id);
		return await LazyServiceProvider.LazyGetRequiredService<FinancePolicyVersionUses>()
			.PreviewAsync("concession", id, entity.AcademicYearId, entity.Version);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_ConcessionPolicy.Add)]
	[UnitOfWork(isTransactional: true)]
	public async Task<ConcessionPolicyDto> UpdateAsync(Guid id, CreateUpdateConcessionPolicyDto input)
	{
		var entity = await GetRequiredAsync(id);
		if (input.ExpectedPolicyVersion.HasValue)
			await LazyServiceProvider.LazyGetRequiredService<FinancePolicyVersionUses>().EnsureAcademicYearAccessAsync(entity.AcademicYearId);
		var adoptVersion = input.UpdateDraftUses || input.UpdateExistingUses;
		FinancePolicyVersionUses.CheckExpectedVersion(input.ExpectedPolicyVersion, entity.Version, adoptVersion,
			ConcessionPolicyErrorCodes.ConcurrencyConflict);
		EnsureConcurrency(entity, input.ConcurrencyStamp);
		if (entity.Status == ConcessionPolicyStatus.Archived)
			throw new BusinessException(ConcessionPolicyErrorCodes.ArchivedPolicyNotEditable);
		if (entity.AcademicYearId != input.AcademicYearId)
			throw new BusinessException(ConcessionPolicyErrorCodes.AcademicYearCannotChange);
		var targetStatus = ConcessionPolicyMapping.ParseStatus(input.Status);
		if (entity.Status == ConcessionPolicyStatus.Active && targetStatus == ConcessionPolicyStatus.Draft &&
			await concessionRequestRepository.AnyAsync(x => x.ConcessionPolicyId == id))
			throw new BusinessException(ConcessionPolicyErrorCodes.PolicyInUse);
		if (entity.Status == ConcessionPolicyStatus.Active && string.IsNullOrWhiteSpace(input.ChangeReason))
			throw new BusinessException(ConcessionPolicyErrorCodes.ChangeReasonRequired);

		var code = string.IsNullOrWhiteSpace(input.PolicyCode) ? entity.PolicyCode : input.PolicyCode.Trim().ToUpperInvariant();
		await EnsureUniqueAsync(input.AcademicYearId, input.PolicyName, code, id);
		if (entity.IsDefault && (!input.IsDefault || targetStatus != ConcessionPolicyStatus.Active))
			throw new BusinessException(ConcessionPolicyErrorCodes.DefaultPolicyCannotBeRemoved);
		var model = ConcessionPolicyMapping.ToUpdateModel(input, code);
		if (model.Status == ConcessionPolicyStatus.Active &&
			!await HasActiveDefaultAsync(input.AcademicYearId))
			model = model with { IsDefault = true };
		if (model.IsDefault)
			await ReplaceExistingDefaultAsync(input.AcademicYearId, id, input.PolicyName, input.ChangeReason);
		// Save the demotion before modifying the tracked replacement: autoSave flushes
		// all tracked changes, and the unique index must never see two active defaults.
		entity.Update(model);
		await repository.UpdateAsync(entity);
		await WriteVersionAsync(entity, "edited", input.ChangeReason);
		if (adoptVersion)
			await LazyServiceProvider.LazyGetRequiredService<FinancePolicyVersionUses>()
				.ApplyAsync("concession", id, entity.AcademicYearId, entity.Version,
					input.ExpectedDraftUseCount, input.UpdateExistingUses, input.ExpectedPublishedUseCount,
					input.ExistingUsesChangeReason ?? input.ChangeReason);
		return ConcessionPolicyMapping.ToDto(entity);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_ConcessionPolicy.Add)]
	public async Task<ConcessionPolicyDto> CloneAsync(Guid id, ConcessionPolicyCloneRequestDto input)
	{
		var source = await GetRequiredReadAsync(id);
		var targetYear = input.TargetAcademicYearId ?? source.AcademicYearId;
		var dto = new CreateUpdateConcessionPolicyDto
		{
			AcademicYearId = targetYear,
			PolicyName = string.IsNullOrWhiteSpace(input.Name)
				? FinanceName.NextCopy(source.PolicyName, await AsyncExecuter.ToListAsync(
					(await repository.GetQueryableAsync()).Where(x => x.AcademicYearId == targetYear)
					.Select(x => x.PolicyName)))
				: FinanceName.Normalize(input.Name),
			Status = "Draft",
			IsDefault = false,
			Description = source.Description,
			ValueSource = source.ValueSource.ToString(),
			CalculationMethod = source.CalculationMethod.ToString(),
			PercentageValue = source.PercentageValue,
			FixedAmount = source.FixedAmount,
			MaximumPercentage = source.MaximumPercentage,
			MaximumFixedAmount = source.MaximumFixedAmount,
			ApplyOn = source.ApplyOn.ToString(),
			AutoCreateRefund = source.AutoCreateRefund,
			RoundingMethod = source.RoundingMethod.ToString(),
			ApplicableConcessionTypeIds = [],
			FeeHeadScope = ConcessionFeeHeadScope.EntireFeeStructure.ToString(),
			ApplicableFeeHeadIds = []
		};
		return await CreateAsync(dto);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_ConcessionPolicy.Delete)]
	public async Task ArchiveAsync(Guid id)
	{
		var entity = await GetRequiredAsync(id);
		if (entity.Status == ConcessionPolicyStatus.Archived) return;
		if (entity.IsDefault)
			throw new BusinessException(ConcessionPolicyErrorCodes.DefaultPolicyCannotBeRemoved);
		entity.Archive();
		await repository.UpdateAsync(entity);
		await WriteVersionAsync(entity, "archived");
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_ConcessionPolicy.Add)]
	public async Task<ConcessionPolicyDto> UnarchiveAsync(Guid id)
	{
		var entity = await GetRequiredAsync(id);
		if (entity.Status != ConcessionPolicyStatus.Archived) return ConcessionPolicyMapping.ToDto(entity);
		entity.Unarchive();
		await repository.UpdateAsync(entity);
		await WriteVersionAsync(entity, "unarchived");
		return ConcessionPolicyMapping.ToDto(entity);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_ConcessionPolicy.View)]
	public async Task<PagedResultDto<FinancePolicyVersionDto>> GetVersionsAsync(
		Guid id, FinancePolicyVersionListRequestDto input)
	{
		if (!await repository.AnyAsync(x => x.Id == id)) throw PolicyNotFound(id);
		var query = (await versionRepository.GetQueryableAsync())
			.Where(x => x.PolicyType == "concession" && x.PolicyId == id);
		var total = await AsyncExecuter.CountAsync(query);
		var items = await AsyncExecuter.ToListAsync(query.OrderByDescending(x => x.VersionNumber)
			.Skip(input.SkipCount).Take(input.MaxResultCount <= 0 ? 50 : input.MaxResultCount)
			.Select(x => new FinancePolicyVersionDto
		{
			Id = x.Id, PolicyType = x.PolicyType, PolicyId = x.PolicyId,
			AcademicYearId = x.AcademicYearId, VersionNumber = x.VersionNumber,
			PolicyName = x.PolicyName, Status = x.Status, SnapshotJson = x.SnapshotJson,
			ChangeAction = x.ChangeAction, ChangeReason = x.ChangeReason,
			CreationTime = x.CreationTime, CreatorId = x.CreatorId
		}));
		await FinancePolicyVersionCreatorResolver.PopulateUserNamesAsync(items, userRepository);
		return new PagedResultDto<FinancePolicyVersionDto>(total, items);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_ConcessionPolicy.View)]
	public async Task<ConcessionPolicySimulateResponseDto> SimulateAsync(Guid id, ConcessionPolicySimulateRequestDto input)
	{
		var entity = await GetRequiredReadAsync(id);
		var amount = calculationService.Calculate(
			entity.ToSnapshot(), input.EligibleBase,
			ConcessionPolicyMapping.ParseRequestedBasis(input.RequestedBasis), input.RequestedValue);
		return new ConcessionPolicySimulateResponseDto
		{
			EligibleBase = input.EligibleBase,
			ConcessionAmount = amount,
			NewOutstanding = Math.Max(0, input.EligibleBase - amount),
			Explanation = $"{entity.ValueSource} / {entity.CalculationMethod}; {entity.RoundingMethod} rounding."
		};
	}

	private async Task<ConcessionPolicy> GetRequiredAsync(Guid id) =>
		await repository.FindAsync(id) ?? throw PolicyNotFound(id);

	private static BusinessException PolicyNotFound(Guid id) =>
		new BusinessException(ConcessionPolicyErrorCodes.PolicyNotFound).WithData("id", id);

	private async Task<ConcessionPolicy> GetRequiredReadAsync(Guid id)
	{
		using var tracking = repository.DisableTracking();
		return await GetRequiredAsync(id);
	}

	private async Task<List<ConcessionPolicyDto>> ReadPoliciesAsync(IQueryable<ConcessionPolicy> query)
	{
		var requests = await concessionRequestRepository.GetQueryableAsync();
		var versions = await versionRepository.GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(PolicyRows(query, requests, versions));
		return rows.Select(row =>
		{
			var dto = ConcessionPolicyMapping.ToDto(row.Policy);
			dto.IsUsedInDownstream = row.IsUsed;
			dto.CurrentVersionId = row.CurrentVersionId;
			return dto;
		}).ToList();
	}

	private sealed record PolicyReadRow(ConcessionPolicy Policy, bool IsUsed, Guid? CurrentVersionId);

	private static IQueryable<ConcessionPolicy> ForAcademicYear(IQueryable<ConcessionPolicy> policies, Guid academicYearId) =>
		policies.Where(x => x.AcademicYearId == academicYearId);

	private static IQueryable<ConcessionPolicy> ById(IQueryable<ConcessionPolicy> policies, Guid id) =>
		policies.Where(x => x.Id == id);

	private static IQueryable<int> CountRows(IQueryable<ConcessionPolicy> query) =>
		query.GroupBy(_ => 1).Select(group => group.Count());

	private static IOrderedQueryable<ConcessionPolicy> DefaultOrder(IQueryable<ConcessionPolicy> query) =>
		query.OrderByDescending(x => x.IsDefault)
			.ThenByDescending(x => x.Status == ConcessionPolicyStatus.Active)
			.ThenByDescending(x => x.CreationTime);

	private static IQueryable<ConcessionPolicy> Page(IOrderedQueryable<ConcessionPolicy> query, int skip, int take) =>
		query.ThenBy(x => x.Id).Skip(skip).Take(take);

	private static IQueryable<PolicyReadRow> PolicyRows(IQueryable<ConcessionPolicy> query,
		IQueryable<ConcessionRequest> requests, IQueryable<FinancePolicyVersion> versions)
	{
		versions = versions.Where(x => x.PolicyType == "concession" && x.Status == "Active");
		// Correlate the current version and usage with each policy on the requested page.
		// This keeps the SQL shape independent of the IDs and versions returned by the page.
		return query.Select(x => new PolicyReadRow(
			x, requests.Any(r => r.ConcessionPolicyId == x.Id),
			x.Status == ConcessionPolicyStatus.Active
				? versions.Where(v => v.PolicyId == x.Id && v.AcademicYearId == x.AcademicYearId && v.VersionNumber == x.Version)
					.Select(v => (Guid?)v.Id).FirstOrDefault()
				: null));
	}

	public static async Task PrepareListPlansAsync(IQueryable<ConcessionPolicy> policies,
		IQueryable<ConcessionRequest> requests, IQueryable<FinancePolicyVersion> versions, CancellationToken token)
	{
		// Prepare the same parameterized count, page and detail expressions as the live reads.
		// Creating and disposing the async enumerator only translates SQL; no policy is read.
		var all = ForAcademicYear(policies, Guid.Empty);
		var current = all.Where(x => x.Status != ConcessionPolicyStatus.Archived);
		foreach (var query in new[] { all, current })
		{
			await FeeSettingsQueryPreparation.PrepareAsync(CountRows(query), token);
			await FeeSettingsQueryPreparation.PrepareAsync(PolicyRows(Page(DefaultOrder(query), 0, 10), requests, versions), token);
		}
		await FeeSettingsQueryPreparation.PrepareAsync(PolicyRows(ById(policies, Guid.Empty), requests, versions), token);
	}

	private async Task EnsureUniqueAsync(Guid yearId, string name, string code, Guid? excludeId)
	{
		var normalizedName = FinanceName.Normalize(name);
		var normalizedCode = code.Trim().ToUpperInvariant();
		var query = await repository.GetQueryableAsync();
		var candidates = await AsyncExecuter.ToListAsync(query.Where(x => x.AcademicYearId == yearId &&
			(!excludeId.HasValue || x.Id != excludeId.Value))
			.Select(x => new { x.PolicyName, x.Status, DuplicateCode = x.PolicyCode.ToUpper() == normalizedCode }));
		var existing = candidates.FirstOrDefault(x => FinanceName.Equals(x.PolicyName, normalizedName));
		if (existing != null)
			throw new BusinessException(ConcessionPolicyErrorCodes.DuplicateName)
				.WithData("Name", normalizedName)
				.WithData("Location", existing.Status == ConcessionPolicyStatus.Archived ? "Archived" : "Current");
		if (candidates.Any(x => x.DuplicateCode))
			throw new BusinessException(ConcessionPolicyErrorCodes.DuplicateCode).WithData("Code", normalizedCode);
	}

	private async Task ReplaceExistingDefaultAsync(
		Guid academicYearId, Guid? excludeId, string replacementName, string? reason)
	{
		var existingDefaults = await repository.GetListAsync(x =>
			x.AcademicYearId == academicYearId && x.IsDefault &&
			(!excludeId.HasValue || x.Id != excludeId.Value));
		foreach (var existingDefault in existingDefaults)
		{
			existingDefault.SetDefault(false);
			await repository.UpdateAsync(existingDefault);
			await WriteVersionAsync(
				existingDefault,
				"default_replaced",
				reason ?? $"Default replaced by {replacementName}.");
		}
	}

	private async Task<bool> HasActiveDefaultAsync(Guid academicYearId) =>
		await repository.AnyAsync(x => x.AcademicYearId == academicYearId &&
			x.Status == ConcessionPolicyStatus.Active && x.IsDefault);

	private async Task WriteVersionAsync(ConcessionPolicy entity, string action, string? reason = null)
	{
		await LazyServiceProvider.LazyGetRequiredService<FinanceAuditWriter>().WriteAsync(entity.AcademicYearId,
			FinanceAuditEntityTypes.ConcessionPolicy, entity.Id, "Concession policy", FinanceAuditActions.Update, $"Policy {action}.");
		// Both repositories share the transactional unit of work. Flush the policy,
		// its audit and immutable snapshot together, including its concurrency stamp.
		await versionRepository.InsertAsync(new FinancePolicyVersion(
			GuidGenerator.Create(), CurrentTenant.Id, "concession", entity.Id,
			entity.AcademicYearId, entity.Version, entity.PolicyName, entity.Status.ToString(),
			ConcessionPolicyMapping.ToSnapshotJson(entity), action, reason), autoSave: true);
	}

	private static void EnsureConcurrency(ConcessionPolicy entity, string? concurrencyStamp)
	{
		if (string.IsNullOrWhiteSpace(concurrencyStamp))
			throw new BusinessException(ConcessionPolicyErrorCodes.ConcurrencyStampRequired);
		if (!string.Equals(entity.ConcurrencyStamp, concurrencyStamp, StringComparison.Ordinal))
			throw new BusinessException(ConcessionPolicyErrorCodes.ConcurrencyConflict);
	}

	private static ConcessionPolicyStatus ParseListStatus(string value) => value.Trim().ToLowerInvariant() switch
	{
		"draft" => ConcessionPolicyStatus.Draft,
		"active" => ConcessionPolicyStatus.Active,
		"archived" => ConcessionPolicyStatus.Archived,
		_ => throw new BusinessException(ConcessionPolicyErrorCodes.InvalidStatus)
	};
}
