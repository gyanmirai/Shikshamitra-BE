using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures.Dtos;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.TenantSettings.AcademicSetups.Standards;
using ShikshaMitra.TenantSettings.Standards;

namespace ShikshaMitra.Finance.Fees.Settings;

[Authorize]
[RemoteService(false)]
public partial class FeeStructureMetadataAppService(
	IRepository<FeeStructureMetadata, Guid> feeStructureMetadataRepository,
	IRepository<FeeStructure, Guid> feeStructureRepository,
	IAcademicYearRepository academicYearRepository,
	IEducationBoardRepository educationBoardRepository,
	IStandardRepository standardRepository,
	IGuidGenerator guidGenerator,
	IFinanceAcademicScopeAccessService scopeAccess
) : ApplicationService, IFeeStructureMetadataAppService
{
	private sealed record MetadataScope(Guid? AcademicYearId, Guid? EducationBoardId, Guid? EducationMediumId,
		Guid? EducationMediumStageId, Guid? StandardId, Guid? DivisionId = null) : IUserScopedEntity;

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.View)]
	public async Task<FeeStructureMetadataListResponse> GetListAsync(Guid academicYearId, int page = 1, int pageSize = 10, string? search = null, string? filters = null)
	{
		var tableQuery = ListFilter.Parse(filters);
		if (page < 1 || pageSize < 1 || pageSize > 100) throw new BusinessException(FeeStructureErrorCodes.InvalidConfiguration);
		var scope = await scopeAccess.GetCurrentUserScopeAsync();
		var query = await feeStructureMetadataRepository.GetQueryableAsync();
		query = query.Where(x => x.AcademicYearId == academicYearId);

		if (!string.IsNullOrWhiteSpace(search))
		{
			var normalizedSearch = search.Trim().ToLowerInvariant();
			query = query.Where(x => x.Name != null && x.Name.ToLower().Contains(normalizedSearch));
		}
		query = tableQuery.Apply(query, MetadataSqlFields, column => column == "name");
		return await GetVisiblePageAsync(query, page, pageSize, scope, tableQuery);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add)]
	public async Task GenerateFeeStructuresAsync(Guid academicYearId)
	{
		var scope = await scopeAccess.GetCurrentUserScopeAsync();
		scopeAccess.EnsureHasAnyAccess(scope);
		// validate that academic year exists
		var academicYear = await academicYearRepository.GetAsync(academicYearId);

		// for each board + medium combination, generate fee structure if not already generated
		var educationBoards = await AsyncExecuter.ToListAsync((await educationBoardRepository.GetQueryableAsync())
			.Where(x => x.AcademicYearId == academicYearId).SelectMany(board => board.EducationMediums, (board, medium) => new
			{
				BoardId = board.Id, board.Type, MediumId = medium.Id, MediumName = medium.Name
			}));

		var accessibleBoards = educationBoards.Where(board => UserScopeQueryExtensions.HasAccessToEntity(
			new MetadataScope(academicYearId, board.BoardId, board.MediumId, null, null), scope)).ToList();
		if (accessibleBoards.Count == 0) return;

		// Hold the year-specific lock through commit so overlapping generation requests see committed metadata.
		await LazyServiceProvider.LazyGetRequiredService<IFeeStructureRevisionLock>().AcquireMetadataGenerationAsync(academicYearId);
		var accessibleMediumIds = accessibleBoards.Select(board => board.MediumId).Distinct().ToArray();
		var existing = await AsyncExecuter.ToListAsync((await feeStructureMetadataRepository.GetQueryableAsync())
			.Where(metadata => metadata.AcademicYearId == academicYearId && metadata.AcademicMediumId.HasValue &&
				Enumerable.Contains(accessibleMediumIds, metadata.AcademicMediumId.Value))
			.Select(metadata => new { metadata.AcademicBoardId, metadata.AcademicMediumId }));
		var existingKeys = existing.Select(metadata => (metadata.AcademicBoardId, metadata.AcademicMediumId)).ToHashSet();
		var missing = new List<FeeStructureMetadata>();
		foreach (var board in accessibleBoards)
		{
			if (!existingKeys.Add((board.BoardId, board.MediumId))) continue;
			missing.Add(new FeeStructureMetadata(
				guidGenerator.Create(),
				CurrentTenant.Id,
				academicYearId,
				board.BoardId,
				board.MediumId,
				null,
				name: $"{academicYear.Name} - {board.Type.ToString()} - {board.MediumName}"));
		}
		if (missing.Count > 0) await feeStructureMetadataRepository.InsertManyAsync(missing, autoSave: true);
	}
}
