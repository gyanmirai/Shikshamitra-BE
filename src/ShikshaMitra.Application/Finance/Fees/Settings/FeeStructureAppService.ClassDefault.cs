using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures.Dtos;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Fees.Settings;

public partial class FeeStructureAppService
{
	private IRepository<FeeStructureClassDefault, Guid> ClassDefaults =>
		LazyServiceProvider.LazyGetRequiredService<IRepository<FeeStructureClassDefault, Guid>>();

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add)]
	public async Task SetClassDefaultAsync(Guid standardId, FeeStructureClassDefaultRequest input)
	{
		var scope = await EnsureStandardScopeAsync(standardId);
		if (input.StructureId is not Guid structureId)
			throw new BusinessException(FeeStructureErrorCodes.ClassDefaultRequired);
		await revisionLock.AcquireClassDefaultAsync(standardId);
		var current = await ClassDefaults.FindAsync(standardId);
		var effectiveId = await ReadEffectiveDefaultIdAsync(standardId, current?.FeeStructureId);
		if (effectiveId == structureId)
			return;
		if (effectiveId != input.ExpectedStructureId)
			throw new BusinessException(FeeStructureErrorCodes.ConcurrencyConflict);

		FeeStructure? structure;
		using (feeStructureRepository.DisableTracking())
		{
			structure = await feeStructureRepository.FindAsync(structureId);
		}
		if (structure == null || structure.StandardId != standardId || structure.TenantId != CurrentTenant.Id)
			throw new BusinessException(FeeStructureErrorCodes.ScopeMismatch);
		var metadata = await GetMetadataReferenceAsync(structure.FeeStructureMetadataId);
		if (metadata.AcademicYearId != scope.AcademicYearId || metadata.AcademicBoardId != scope.EducationBoardId ||
			metadata.AcademicMediumId != scope.EducationMediumId)
			throw new BusinessException(FeeStructureErrorCodes.ScopeMismatch);
		if ((await PublishedFeeStructureSelection.GetReplacedIdsAsync(feeStructureRepository, [structureId])).Contains(structureId))
			throw new BusinessException(FeeStructureErrorCodes.DefaultRequiresPublication);

		await SaveClassDefaultAsync(current, structure);
	}

	private async Task<Guid?> ReadEffectiveDefaultIdAsync(Guid standardId, Guid? selectedId)
	{
		var publishedIds = await AsyncExecuter.ToListAsync((await feeStructureRepository.GetQueryableAsync())
			.Where(row => row.StandardId == standardId && row.IsLocked)
			.OrderBy(row => row.CreationTime).ThenBy(row => row.Id).Select(row => row.Id));
		return await ResolveClassDefaultIdAsync(selectedId, publishedIds.ToArray());
	}

	private async Task<Guid?> ResolveClassDefaultIdAsync(Guid? selectedId, Guid[] publishedIds) =>
		PublishedFeeStructureSelection.ResolveClassDefault(selectedId, publishedIds,
			await PublishedFeeStructureSelection.GetReplacedIdsAsync(feeStructureRepository, publishedIds));

	private async Task SaveClassDefaultAsync(FeeStructureClassDefault? current, FeeStructure structure)
	{
		var selection = current ?? new FeeStructureClassDefault(structure.StandardId, structure.TenantId);
		selection.Select(structure);
		if (current == null)
			await ClassDefaults.InsertAsync(selection, autoSave: true);
		else
			await ClassDefaults.UpdateAsync(selection, autoSave: true);
	}
}
