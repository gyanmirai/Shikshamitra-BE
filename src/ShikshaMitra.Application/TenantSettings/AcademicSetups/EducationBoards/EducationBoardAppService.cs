using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.TenantSettings.EducationBoards;

[Authorize]
public class EducationBoardAppService(
	IEducationBoardRepository educationBoardRepository,
	EducationBoardManager educationBoardManager,
	AcademicHierarchyQueryScope queryScope,
	AcademicHierarchyReader hierarchy,
	IUserScopeAccessService scopeAccess) : CrudAppService<
	EducationBoard,
	EducationBoardDto,
	Guid,
	PagedAndSortedResultRequestDto,
	CreateUpdateEducationBoardDto>(educationBoardRepository), IEducationBoardAppService
{
	[Volo.Abp.RemoteService(false)]
	public async Task<ListResultDto<EducationBoardDto>> GetHierarchyAsync(Guid academicYearId)
	{
		await CheckGetListPolicyAsync();
		if (academicYearId == Guid.Empty) throw new Volo.Abp.Validation.AbpValidationException("AcademicYearId is required.");
		return new(await hierarchy.ReadAsync(academicYearId));
	}
	public override async Task<EducationBoardDto> GetAsync(Guid id)
	{
		await CheckGetPolicyAsync();
		return (await hierarchy.ReadAsync(null, id)).FirstOrDefault()
			?? throw new Volo.Abp.Authorization.AbpAuthorizationException();
	}
	protected override async Task<IQueryable<EducationBoard>> CreateFilteredQueryAsync(PagedAndSortedResultRequestDto input) =>
		await queryScope.BoardsAsync(await base.CreateFilteredQueryAsync(input));
	protected override IQueryable<EducationBoard> ApplySorting(IQueryable<EducationBoard> query, PagedAndSortedResultRequestDto input) =>
		string.IsNullOrWhiteSpace(input.Sorting) ? query.OrderBy(x => x.Type).ThenBy(x => x.Id) : base.ApplySorting(query, input);
	public Task<System.Collections.Generic.List<EducationBoardOptionDto>> GetOptionsAsync() => Task.FromResult(
		Enum.GetValues<EducationBoardType>().Select(type => new EducationBoardOptionDto
		{
			Value = type, Label = EducationBoardNames.DisplayName(type)
		}).ToList());

	public override async Task<EducationBoardDto> CreateAsync(CreateUpdateEducationBoardDto input)
	{
		EducationBoard educationBoard = await educationBoardManager.CreateAsync(
			input.AcademicYearId,
			input.Type,
			input.StartDate,
			input.EndDate,
			input.CustomName
		);

		await educationBoardRepository.InsertAsync(educationBoard);
		return ObjectMapper.Map<EducationBoard, EducationBoardDto>(educationBoard);
	}

	[RemoteService(false)]
	[Authorize(ShikshaMitraSubmodulePermissions.InstituteSetup.AcademicSetup.Edit)]
	public async Task<IReadOnlyList<EducationBoardUsage>> GetEditImpactAsync(Guid id)
	{
		var board = await GetEditableBoardAsync(id);
		return await educationBoardRepository.GetUsagesAsync(board.Id, CurrentTenant.Id!.Value);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.InstituteSetup.AcademicSetup.Edit)]
	[UnitOfWork(isTransactional: true, isolationLevel: IsolationLevel.Serializable)]
	public override async Task<EducationBoardDto> UpdateAsync(Guid id, CreateUpdateEducationBoardDto input)
	{
		var educationBoard = await GetEditableBoardAsync(id);
		var usages = await educationBoardRepository.GetUsagesAsync(id, CurrentTenant.Id!.Value);
		if (usages.Count > 0) throw new BusinessException(TenantSettingsDomainErrorCodes.EducationBoardInUse);

		await educationBoardManager.UpdateAsync(educationBoard, input.Type, input.StartDate, input.EndDate, input.CustomName);
		return ObjectMapper.Map<EducationBoard, EducationBoardDto>(educationBoard);
	}

	private async Task<EducationBoard> GetEditableBoardAsync(Guid id)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.InstituteSetup.AcademicSetup.Edit);
		var tenantId = CurrentTenant.Id ?? throw new AbpAuthorizationException();
		var query = await educationBoardRepository.GetQueryableAsync();
		var board = await AsyncExecuter.FirstOrDefaultAsync(query.Where(x => x.Id == id &&
			x.TenantId == tenantId && x.AcademicYear.TenantId == tenantId)) ?? throw new AbpAuthorizationException();
		var scope = await scopeAccess.GetCurrentUserScopeAsync();
		if (!scope.HasTenantWideScope() && !scope.WildcardBoardAcademicYearIds.Contains(board.AcademicYearId) &&
			!scope.WildcardMediumBoardIds.Contains(board.Id))
		{
			throw new AbpAuthorizationException();
		}
		return board;
	}

	public async override Task<PagedResultDto<EducationBoardDto>>
		GetListAsync(PagedAndSortedResultRequestDto input)
	{
		await CheckGetListPolicyAsync();
		var query = await CreateFilteredQueryAsync(input);
		var total = await AsyncExecuter.CountAsync(query);
		var items = await hierarchy.ReadBoardsAsync(ApplyPaging(ApplySorting(query, input), input));
		return new(total, items);
	}
}
