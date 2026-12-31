using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.AcademicYears;
using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.TenantSettings.AcademicYears;

[Authorize]
public class AcademicYearAppService(
	IAcademicYearRepository academicYearRepository,
	IEmployeeDirectoryReader<AcademicYear> years,
	Lazy<AcademicYearManager> academicYearManager,
	Lazy<IUserScopeAccessService> scopeAccess)
	:
		CrudAppService<AcademicYear, AcademicYearDto, Guid, PagedAndSortedResultRequestDto,
			CreateUpdateAcademicYearDto>(academicYearRepository),
		IAcademicYearsAppService
{
	public override async Task<PagedResultDto<AcademicYearDto>> GetListAsync(PagedAndSortedResultRequestDto input)
	{
		await CheckGetListPolicyAsync();
		var query = await years.GetQueryableAsync();
		var page = ApplyPaging(ApplySorting(query, input), input);
		var items = await AsyncExecuter.ToListAsync(page.Select(year => new AcademicYearDto
		{
			Id = year.Id, Name = year.Name,
			StartDate = year.StartDate, EndDate = year.EndDate,
			StartYear = year.StartDate, EndYear = year.EndDate,
			CreationTime = year.CreationTime, CreatorId = year.CreatorId,
			LastModificationTime = year.LastModificationTime, LastModifierId = year.LastModifierId
		}));

		// A short page gives the exact total unless the requested offset is past the last row.
		var total = items.Count < input.MaxResultCount && (input.SkipCount == 0 || items.Count > 0)
			? (long)input.SkipCount + items.Count
			: await AsyncExecuter.LongCountAsync(query);
		return new(total, items);
	}

	// The shared year picker always orders by name. Avoid initializing the dynamic parser on first entry.
	protected override IQueryable<AcademicYear> ApplySorting(IQueryable<AcademicYear> query, PagedAndSortedResultRequestDto input) =>
		string.Equals(input.Sorting, nameof(AcademicYear.Name), StringComparison.OrdinalIgnoreCase)
			? query.OrderBy(year => year.Name)
			: base.ApplySorting(query, input);

	public override async Task<AcademicYearDto> CreateAsync(CreateUpdateAcademicYearDto input)
	{
		await AuthorizeYearWriteAsync(ShikshaMitraSubmodulePermissions.InstituteSetup.AcademicSetup.Add);
		AcademicYear academicYear = await academicYearManager.Value.CreateAsync(
			input.Name,
			input.StartYear,
			input.EndYear
		);

		await academicYearRepository.InsertAsync(academicYear);
		return ObjectMapper.Map<AcademicYear, AcademicYearDto>(academicYear);
	}

	public override async Task<AcademicYearDto> UpdateAsync(Guid id, CreateUpdateAcademicYearDto input)
	{
		var tenantId = await AuthorizeYearWriteAsync(ShikshaMitraSubmodulePermissions.InstituteSetup.AcademicSetup.Edit, id);
		var academicYear = await academicYearRepository.GetAsync(year => year.Id == id && year.TenantId == tenantId);
		await academicYearManager.Value.UpdateAsync(academicYear, input.Name, input.StartYear, input.EndYear);
		return ObjectMapper.Map<AcademicYear, AcademicYearDto>(academicYear);
	}

	public override async Task DeleteAsync(Guid id)
	{
		var tenantId = await AuthorizeYearWriteAsync(ShikshaMitraSubmodulePermissions.InstituteSetup.AcademicSetup.Delete, id);
		var academicYear = await academicYearRepository.GetAsync(year => year.Id == id && year.TenantId == tenantId);
		await academicYearRepository.DeleteAsync(academicYear);
	}

	private async Task<Guid> AuthorizeYearWriteAsync(string permission, Guid? academicYearId = null)
	{
		await AuthorizationService.CheckAsync(permission);
		var tenantId = CurrentTenant.Id ?? throw new AbpAuthorizationException();
		var scope = await scopeAccess.Value.GetCurrentUserScopeAsync();
		if (scope.TenantId != tenantId || !scope.HasAcademicYearWideScope(academicYearId))
			throw new AbpAuthorizationException();

		return tenantId;
	}
}
