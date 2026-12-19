using System;
using ShikshaMitra.Groups;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.AnnouncementTypes;
using ShikshaMitra.Communication.Settings;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
    private IRepository<CommunicationPriority, Guid> PriorityRepository =>
        LazyServiceProvider.LazyGetRequiredService<IRepository<CommunicationPriority, Guid>>();

    private IRepository<AnnouncementType, Guid> AnnouncementTypeRepository =>
        LazyServiceProvider.LazyGetRequiredService<IRepository<AnnouncementType, Guid>>();

    private ICommunicationSettingsLock SettingsLock =>
        LazyServiceProvider.LazyGetRequiredService<ICommunicationSettingsLock>();

    private async Task ApplySettingReferencesAsync(CommunicationCampaign campaign,
        CreateUpdateCommunicationCampaignDto input, bool copying = false)
    {
        var existingLegacyLevel = campaign.ImportanceLevel;
        campaign.ImportanceLevel = input.ImportanceLevel ?? existingLegacyLevel;
        if (CurrentTenant.Id is not Guid tenantId) return;

        if (input.SourceModule == CommunicationSourceModule.Manual
            && string.Equals(input.CampaignType?.Trim(), "Announcement", StringComparison.OrdinalIgnoreCase)
            && input.ImportanceLevel.HasValue && !input.PriorityId.HasValue)
        {
            if (existingLegacyLevel != input.ImportanceLevel)
                campaign.PriorityId = null;
        }
        else
        {
            await SettingsLock.AcquireAsync(tenantId, "priorities");
            var requestedPriority = input.PriorityId
                ?? (!input.ImportanceLevel.HasValue || existingLegacyLevel == input.ImportanceLevel
                    ? campaign.PriorityId : null);
            var priority = await ResolvePriorityAsync(tenantId, requestedPriority, input.ImportanceLevel,
                campaign.PriorityId, copying, useDefault: !requestedPriority.HasValue && !input.ImportanceLevel.HasValue,
                permitLegacyFallback: true);
            campaign.PriorityId = priority?.Id;
            campaign.ImportanceLevel = priority?.LegacyLevel ?? input.ImportanceLevel ?? existingLegacyLevel;
        }

        if (!input.AnnouncementTypeId.HasValue)
        {
            campaign.AnnouncementTypeId = null;
            return;
        }

        await SettingsLock.AcquireAsync(tenantId, "announcement-types");
        var type = await AnnouncementTypeRepository.FindAsync(x => x.TenantId == tenantId
            && x.Id == input.AnnouncementTypeId);
        if (copying && type?.IsActive != true)
        {
            type = await AnnouncementTypeRepository.FindAsync(x => x.TenantId == tenantId
                && x.AcademicMediumId == null && x.IsActive && x.IsDefault);
            campaign.AnnouncementTypeId = type?.Id;
            if (type is null) return;
        }
        if (type is null || (!type.IsActive && campaign.AnnouncementTypeId != type.Id)
            || (type.AcademicMediumId.HasValue && campaign.AnnouncementTypeId != type.Id))
        {
            throw new BusinessException(CommunicationSettingRules.Archived);
        }

        campaign.AnnouncementTypeId = type.Id;
        if (!type.HasBeenUsed)
        {
            type.HasBeenUsed = true;
            await AnnouncementTypeRepository.UpdateAsync(type);
        }
    }

    private async Task<CommunicationPriority?> ResolvePriorityAsync(Guid tenantId, Guid? requestedId,
        CommunicationImportanceLevel? legacyLevel, Guid? previousId, bool copying = false,
        bool useDefault = false, bool permitLegacyFallback = false)
    {
        if (!requestedId.HasValue && !legacyLevel.HasValue && !useDefault) return null;

        var query = (await PriorityRepository.GetQueryableAsync()).Where(x => x.TenantId == tenantId);
        var priority = requestedId.HasValue
            ? await AsyncExecuter.FirstOrDefaultAsync(query.Where(x => x.Id == requestedId))
            : legacyLevel.HasValue ? await AsyncExecuter.FirstOrDefaultAsync(query.Where(x => x.LegacyLevel == legacyLevel)) : null;

        if (useDefault || (copying && priority?.IsActive != true)
            || (permitLegacyFallback && !requestedId.HasValue && priority is { IsActive: false }
                && priority.Id != previousId))
        {
            priority = await AsyncExecuter.FirstOrDefaultAsync(query.Where(x => x.IsActive && x.IsDefault));
        }
        else if ((priority is null && requestedId.HasValue)
            || (priority is { IsActive: false } && priority.Id != previousId))
        {
            throw new BusinessException(CommunicationSettingRules.Archived);
        }

        if (priority is { HasBeenUsed: false })
        {
            priority.HasBeenUsed = true;
            await PriorityRepository.UpdateAsync(priority);
        }
        return priority;
    }

    private async Task ApplyApprovalPriorityAsync(CommunicationApprovalRule rule,
        CreateUpdateCommunicationApprovalRuleDto input)
    {
        if (CurrentTenant.Id is not Guid tenantId) return;
        await SettingsLock.AcquireAsync(tenantId, "priorities");
        var priority = await ResolvePriorityAsync(tenantId, input.PriorityId, input.ImportanceLevel, rule.PriorityId);
        rule.PriorityId = priority?.Id;
        rule.ImportanceLevel = priority is null ? input.ImportanceLevel : priority.LegacyLevel;
    }

    private async Task<CommunicationCampaignDto> MapCampaignWithSettingsAsync(CommunicationCampaign campaign, bool canManageAnnouncement = true)
    {
        var sentAnnouncementIds = await FindPartiallySentAnnouncementIdsAsync([campaign]);
        var dto = MapCampaign(campaign, sentAnnouncementIds.Contains(campaign.Id), canManageAnnouncement);
        await EnrichCampaignSettingsAsync([dto]);
        return dto;
    }

    private async Task EnrichCampaignSettingsAsync(IReadOnlyList<CommunicationCampaignDto> campaigns)
    {
        var priorityIds = campaigns.Where(x => x.PriorityId.HasValue).Select(x => x.PriorityId!.Value).Distinct().ToArray();
        var typeIds = campaigns.Where(x => x.AnnouncementTypeId.HasValue)
            .Select(x => x.AnnouncementTypeId!.Value).Distinct().ToArray();
        var tenant = CurrentTenant.Id;
        var announcementGroups = campaigns.Where(campaign => IsAnnouncementCampaign(campaign.CampaignType)).ToList();
        var groupIds = announcementGroups.SelectMany(campaign => campaign.AudienceDefinition.GroupIds).Distinct().ToArray();
        if (groupIds.Length > 0)
        {
            var repository = LazyServiceProvider.LazyGetRequiredService<IGroupRepository>();
            var names = (await AsyncExecuter.ToListAsync((await repository.GetQueryableAsync())
                .Where(group => group.TenantId == tenant && Enumerable.Contains(groupIds, group.Id))
                .Select(group => new { group.Id, group.Name, group.AcademicYearId })))
                .ToDictionary(group => group.Id);
            foreach (var campaign in announcementGroups)
            {
                foreach (var id in campaign.AudienceDefinition.GroupIds)
                    if (names.TryGetValue(id, out var group) && campaign.AcademicYearId == group.AcademicYearId)
                        campaign.GroupNames[id] = group.Name;
            }
        }

        var creatorIds = campaigns.Select(campaign => campaign.CreatorId).OfType<Guid>().Distinct().ToArray();

        if (tenant.HasValue && creatorIds.Length != 0)
        {
            var users = LazyServiceProvider.LazyGetRequiredService<IRepository<IdentityUser, Guid>>();
            var creators = (await AsyncExecuter.ToListAsync((await users.GetQueryableAsync())
                .Where(user => user.TenantId == tenant && Enumerable.Contains(creatorIds, user.Id))
                .Select(user => new { user.Id, user.Name, user.Surname, user.UserName })))
                .ToDictionary(user => user.Id);
            foreach (var campaign in campaigns)
            {
                if (campaign.CreatorId is not Guid creatorId || !creators.TryGetValue(creatorId, out var creator))
                    continue;
                var displayName = string.Join(" ", new[] { creator.Name, creator.Surname }
                    .Where(part => !string.IsNullOrWhiteSpace(part)));
                campaign.CreatorName = displayName.IsNullOrWhiteSpace() ? creator.UserName : displayName;
            }
        }

        if (priorityIds.Length != 0)
        {
            var priorityQuery = await PriorityRepository.GetQueryableAsync();
            var priorities = (await AsyncExecuter.ToListAsync(priorityQuery
                .Where(x => x.TenantId == tenant && Enumerable.Contains(priorityIds, x.Id)))).ToDictionary(x => x.Id);
            foreach (var campaign in campaigns)
            {
                if (campaign.PriorityId is Guid id && priorities.TryGetValue(id, out var priority))
                {
                    campaign.PriorityName = priority.Name;
                    campaign.PriorityBadgeColor = priority.BadgeColor;
                }
            }
        }

        if (typeIds.Length != 0)
        {
            var typeQuery = await AnnouncementTypeRepository.GetQueryableAsync();
            var types = (await AsyncExecuter.ToListAsync(typeQuery
                .Where(x => x.TenantId == tenant && Enumerable.Contains(typeIds, x.Id)))).ToDictionary(x => x.Id);
            foreach (var campaign in campaigns)
            {
                if (campaign.AnnouncementTypeId is Guid id && types.TryGetValue(id, out var type))
                {
                    campaign.AnnouncementTypeName = type.AnnouncementTypeName;
                }
            }
        }
    }
}
