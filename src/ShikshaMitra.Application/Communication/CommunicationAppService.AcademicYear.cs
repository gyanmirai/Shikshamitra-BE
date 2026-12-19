using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Groups;
using ShikshaMitra.Students;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Application.Dtos;
using Microsoft.AspNetCore.Authorization;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
	private async Task<UserScopeContext?> RequireCampaignAcademicYearAsync(Guid? academicYearId)
	{
		if (!academicYearId.HasValue)
			return null;

		var academicYears = LazyServiceProvider.LazyGetRequiredService<IAcademicYearRepository>();
		var year = await academicYears.FindAsync(academicYearId.Value);
		if (year == null || year.IsDeleted || year.TenantId != CurrentTenant.Id || !CurrentUser.Id.HasValue)
			throw new AbpAuthorizationException();

		var scopes = LazyServiceProvider.LazyGetRequiredService<IUserScopeService>();
		var scope = await scopes.GetUserScopeAsync(CurrentUser.Id.Value);
		if (!scope.HasTenantWideScope() && !scope.AcademicYearIds.Contains(year.Id))
			throw new AbpAuthorizationException();
		return scope;
	}

	private async Task RequireStoredCampaignAcademicYearAsync(Guid? academicYearId)
	{
		if (academicYearId.HasValue)
		{
			await RequireCampaignAcademicYearAsync(academicYearId);
			return;
		}

		if (!await CanReadUnassignedCampaignYearAsync())
			throw new AbpAuthorizationException();
	}

	private async Task<bool> RequireSelectedCampaignAcademicYearAsync(CommunicationCampaign campaign, Guid? selectedAcademicYearId,
		bool requireFullAnnouncementScope = true)
	{
		await RequireStoredCampaignAcademicYearAsync(campaign.AcademicYearId);
		if (selectedAcademicYearId.HasValue && campaign.AcademicYearId != selectedAcademicYearId)
			throw new EntityNotFoundException(typeof(CommunicationCampaign), campaign.Id);
		return await RequireAnnouncementScopeAsync(campaign, requireFullAnnouncementScope);
	}

	private async Task<bool> CanReadUnassignedCampaignYearAsync()
	{
		if (CurrentUser.Id is not { } userId)
			return false;

		var scopes = LazyServiceProvider.LazyGetRequiredService<IUserScopeService>();
		return (await scopes.GetUserScopeAsync(userId)).HasTenantWideScope();
	}

	private async Task<IQueryable<CommunicationCampaign>> FilterCampaignAcademicYearAsync(
		IQueryable<CommunicationCampaign> campaigns, Guid? academicYearId, bool requireYearWideScope = false)
	{
		if (academicYearId.HasValue)
		{
			var yearScope = await RequireCampaignAcademicYearAsync(academicYearId);
			if (requireYearWideScope && yearScope?.HasAcademicYearWideScope(academicYearId) != true)
				throw new AbpAuthorizationException();
			return campaigns.Where(campaign => campaign.AcademicYearId == academicYearId);
		}
		if (requireYearWideScope)
			throw new AbpAuthorizationException();

		if (!CurrentUser.Id.HasValue)
			return campaigns.Where(_ => false);

		var scopes = LazyServiceProvider.LazyGetRequiredService<IUserScopeService>();
		var scope = await scopes.GetUserScopeAsync(CurrentUser.Id.Value);
		var years = scope.AcademicYearIds;
		return scope.HasTenantWideScope()
			? campaigns
			: campaigns.Where(campaign => campaign.AcademicYearId.HasValue && Enumerable.Contains(years, campaign.AcademicYearId.Value));
	}

	private async Task<UserScopeContext> RequireAcademicAudienceLookupAsync(Guid academicYearId)
	{
		if (!await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Communication.Announcements.Add))
			await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Campaigns.Add);

		return (await RequireCampaignAcademicYearAsync(academicYearId))!;
	}

	public async Task<PagedResultDto<CommunicationGroupAudienceDto>> GetGroupAudienceAsync(
		CommunicationAcademicAudienceRequestDto input)
	{
		await RequireAcademicAudienceLookupAsync(input.AcademicYearId);
		var groups = LazyServiceProvider.LazyGetRequiredService<IGroupRepository>();
		var query = (await groups.GetQueryableAsync()).Where(group => group.AcademicYearId == input.AcademicYearId);
		var scope = await GetAnnouncementUserScopeAsync();
		if (!scope.HasAcademicYearWideScope(input.AcademicYearId))
		{
			var access = await AnnouncementScope.LoadAsync(input.AcademicYearId, scope);
			var candidates = await AsyncExecuter.ToListAsync(query.Select(group => group.Id));
			var allowed = new System.Collections.Generic.List<Guid>();
			foreach (var id in candidates)
				if (await access.MatchesGroupAsync(id)) allowed.Add(id);
			var ids = allowed.ToArray();
			query = query.Where(group => Enumerable.Contains(ids, group.Id));
		}
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToUpperInvariant();
			query = query.Where(group => group.Name.ToUpper().Contains(search));
		}

		var total = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(query.OrderBy(group => group.Name).ThenBy(group => group.Id)
			.Skip(input.SkipCount).Take(Math.Clamp(input.MaxResultCount, 1, 50))
			.Select(group => new CommunicationGroupAudienceDto(group.Id, group.Name)));
		return new PagedResultDto<CommunicationGroupAudienceDto>(total, rows);
	}

	public async Task<PagedResultDto<CommunicationStudentAudienceDto>> GetStudentAudienceAsync(
		CommunicationAcademicAudienceRequestDto input)
	{
		var scope = await RequireAcademicAudienceLookupAsync(input.AcademicYearId);
		var students = LazyServiceProvider.LazyGetRequiredService<IStudentRepository>();
		var query = CommunicationAcademicAudience.InYear(await students.GetQueryableWithoutAutoIncludesAsync(),
			input.AcademicYearId, scope);
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToUpperInvariant();
			query = query.Where(student => ((student.FirstName ?? "") + " " + (student.LastName ?? "")).ToUpper().Contains(search)
				|| (student.GrNumber != null && student.GrNumber.ToUpper().Contains(search)));
		}

		var total = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(query.OrderBy(student => student.FirstName)
			.ThenBy(student => student.LastName).ThenBy(student => student.Id)
			.Skip(input.SkipCount).Take(Math.Clamp(input.MaxResultCount, 1, 50))
			.Select(student => new CommunicationStudentAudienceDto(student.Id,
				((student.FirstName ?? "") + " " + (student.LastName ?? "")).Trim(), student.GrNumber,
				student.RollNo, student.Division == null ? null : student.Division.Name)));
		return new PagedResultDto<CommunicationStudentAudienceDto>(total, rows);
	}

	private async Task<CommunicationAudienceResolutionResult> ResolveAcademicAudienceAsync(Guid campaignId,
		CommunicationAudienceDefinitionDto audience, Guid? academicYearId, bool includeEmailAudience = false,
		bool includeAnnouncementFields = false)
	{
		var hasStudentCriteria = audience.AutoGroup != null || audience.StudentIds.Count > 0 || audience.ClassIds.Count > 0
			|| audience.DivisionIds.Count > 0 || audience.GroupIds.Count > 0 || audience.UserIds.Count > 0;
		var scope = hasStudentCriteria ? await RequireCampaignAcademicYearAsync(academicYearId) : null;
		return await _audienceResolver.ResolveAsync(campaignId, audience, academicYearId, scope, includeEmailAudience, includeAnnouncementFields);
	}

	private static void RequireCampaignUpdateYear(Guid? existingYearId, CreateUpdateCommunicationCampaignDto input)
	{
		if (input.AcademicYearId.HasValue && existingYearId != input.AcademicYearId)
			throw new BusinessException("Communication:AcademicYearCannotChange");

		input.AcademicYearId ??= existingYearId;
	}
}
