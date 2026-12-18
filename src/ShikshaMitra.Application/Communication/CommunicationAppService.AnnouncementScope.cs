using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Communication;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.Authorization;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
	private AnnouncementAdministrativeScope AnnouncementScope =>
		LazyServiceProvider.LazyGetRequiredService<AnnouncementAdministrativeScope>();

	private async Task<UserScopeContext> GetAnnouncementUserScopeAsync()
	{
		if (CurrentUser.Id is not { } userId) throw new AbpAuthorizationException();
		return await LazyServiceProvider.LazyGetRequiredService<IUserScopeService>().GetUserScopeAsync(userId);
	}

	private async Task<bool> RequireAnnouncementScopeAsync(CommunicationCampaign campaign, bool requireFullScope)
	{
		if (!IsAnnouncementCampaign(campaign.CampaignType)) return true;
		var scope = await GetAnnouncementUserScopeAsync();
		if (scope.HasAcademicYearWideScope(campaign.AcademicYearId)) return true;
		var audience = Deserialize(campaign.AudienceDefinitionJson, new CommunicationAudienceDefinitionDto());
		if (campaign.AcademicYearId is not { } yearId || !scope.AcademicYearIds.Contains(yearId))
			throw new AbpAuthorizationException();
		if (IsUnassignedDraft(campaign.CreatorId, campaign.Status, audience, campaign.AcademicMediumId)) return true;
		var access = await AnnouncementScope.LoadAsync(yearId, scope);
		if (await access.MatchesAudienceAsync(audience, campaign.AcademicMediumId)) return true;
		if (requireFullScope || !await access.MatchesAudienceAsync(audience, campaign.AcademicMediumId, requireFullScope: false))
			throw new AbpAuthorizationException();
		return false;
	}

	private async Task RequireAnnouncementInputScopeAsync(CreateUpdateCommunicationCampaignDto input)
	{
		if (!IsAnnouncementCampaign(input.CampaignType)) return;
		await RequireAnnouncementAudienceScopeAsync(input.AcademicYearId, input.AudienceDefinition, input.AcademicMediumId, allowEmpty: true);
	}

	private async Task RequireAnnouncementAudienceScopeAsync(Guid? yearId, CommunicationAudienceDefinitionDto audience,
		Guid? legacyMediumId = null, bool allowEmpty = false)
	{
		var scope = await GetAnnouncementUserScopeAsync();
		if (scope.HasAcademicYearWideScope(yearId)) return;
		if (!yearId.HasValue || !scope.AcademicYearIds.Contains(yearId.Value))
			throw new AbpAuthorizationException();
		if (allowEmpty && IsEmptyAudience(audience, legacyMediumId)) return;
		var access = await AnnouncementScope.LoadAsync(yearId.Value, scope);
		if (!await access.MatchesAudienceAsync(audience, legacyMediumId))
			throw new AbpAuthorizationException();
	}

	private async Task<IQueryable<CommunicationCampaign>> FilterAnnouncementScopeAsync(
		IQueryable<CommunicationCampaign> campaigns, HashSet<Guid>? readOnlyAnnouncements = null,
		bool requireFullScope = false)
	{
		// A generic communication list may include announcements; their own View grant applies.
		if (!await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Communication.Announcements.View))
			return campaigns.Where(campaign => campaign.CampaignType == null || campaign.CampaignType.Trim().ToLower() != "announcement");
		var scope = await GetAnnouncementUserScopeAsync();
		if (scope.HasTenantWideScope()) return campaigns;
		var candidates = await AsyncExecuter.ToListAsync(campaigns.Where(campaign =>
			campaign.CampaignType != null && campaign.CampaignType.Trim().ToLower() == "announcement")
			.Select(campaign => new { campaign.Id, campaign.AcademicYearId, campaign.AcademicMediumId,
				campaign.AudienceDefinitionJson, campaign.CreatorId, campaign.Status }));
		var allowed = new List<Guid>();
		foreach (var year in candidates.GroupBy(campaign => campaign.AcademicYearId))
		{
			if (!year.Key.HasValue || !scope.AcademicYearIds.Contains(year.Key.Value)) continue;
			if (scope.HasAcademicYearWideScope(year.Key))
			{
				allowed.AddRange(year.Select(campaign => campaign.Id));
				continue;
			}
			var access = await AnnouncementScope.LoadAsync(year.Key.Value, scope);
			foreach (var campaign in year)
			{
				var audience = Deserialize(campaign.AudienceDefinitionJson, new CommunicationAudienceDefinitionDto());
				if (IsUnassignedDraft(campaign.CreatorId, campaign.Status, audience, campaign.AcademicMediumId) ||
					await access.MatchesAudienceAsync(audience, campaign.AcademicMediumId))
				{
					allowed.Add(campaign.Id);
				}
				else if (!requireFullScope && await access.MatchesAudienceAsync(audience, campaign.AcademicMediumId, requireFullScope: false))
				{
					allowed.Add(campaign.Id);
					readOnlyAnnouncements?.Add(campaign.Id);
				}
			}
		}
		var ids = allowed.ToArray();
		return campaigns.Where(campaign => campaign.CampaignType == null ||
			campaign.CampaignType.Trim().ToLower() != "announcement" || Enumerable.Contains(ids, campaign.Id));
	}

	private async Task<IQueryable<UsageLedgerEntry>> FilterAnnouncementUsageAsync(IQueryable<UsageLedgerEntry> usage)
	{
		var announcements = (await _campaignRepository.GetQueryableAsync()).Where(campaign =>
			campaign.CampaignType != null && campaign.CampaignType.Trim().ToLower() == "announcement");
		var scoped = await FilterCampaignAcademicYearAsync(announcements, null);
		var allowed = (await FilterAnnouncementScopeAsync(scoped, requireFullScope: true)).Select(campaign => campaign.Id);
		var all = announcements.Select(campaign => campaign.Id);
		return usage.Where(entry => !entry.CampaignId.HasValue || !all.Contains(entry.CampaignId.Value) ||
			allowed.Contains(entry.CampaignId.Value));
	}

	private bool IsUnassignedDraft(Guid? creatorId, CommunicationCampaignStatus status,
		CommunicationAudienceDefinitionDto audience, Guid? mediumId) =>
		creatorId.HasValue && creatorId == CurrentUser.Id && status == CommunicationCampaignStatus.Draft &&
		IsEmptyAudience(audience, mediumId);

	private static bool IsEmptyAudience(CommunicationAudienceDefinitionDto audience, Guid? mediumId) =>
		!mediumId.HasValue && (audience.AutoGroup == null || AnnouncementScopeValidation.GetIssue(audience.AutoGroup) == null &&
			audience.AutoGroup.Roles.Count == 0) &&
		audience.GroupIds.Count == 0 && audience.OrganizationIds.Count == 0 && audience.ClassIds.Count == 0 &&
		audience.DivisionIds.Count == 0 && audience.StudentIds.Count == 0 && audience.ParentGuardianIds.Count == 0 &&
		audience.EmployeeIds.Count == 0 && audience.UserIds.Count == 0 && audience.Roles.Count == 0 &&
		audience.Filters.Count == 0 && audience.ExplicitRecipients.Count == 0;
}
