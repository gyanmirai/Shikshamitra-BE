using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Application.Contracts.Communication.Settings;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Communication;

namespace ShikshaMitra.Communication.Settings;

[Authorize]
[RemoteService(false)]
public class CommunicationPriorityLookupAppService(IRepository<CommunicationPriority, Guid> priorities)
    : ApplicationService, ICommunicationPriorityLookupAppService
{
    public async Task<List<CommunicationPriorityOption>> ListAsync()
    {
        if (CurrentTenant.Id is not Guid tenantId
            || !(await AuthorizationService.IsGrantedAsync(Permissions.Campaigns.View)
                || await AuthorizationService.IsGrantedAsync(Permissions.Campaigns.Add)
                || await AuthorizationService.IsGrantedAsync(Permissions.Announcements.View)
                || await AuthorizationService.IsGrantedAsync(Permissions.Announcements.Add)
                || await AuthorizationService.IsGrantedAsync(Permissions.Settings_ApprovalRules.Add)))
        {
            throw new AbpAuthorizationException();
        }

        var query = await priorities.GetQueryableAsync();
        return await AsyncExecuter.ToListAsync(query.Where(x => x.TenantId == tenantId && x.IsActive)
            .OrderBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new CommunicationPriorityOption(
                x.Id, x.Name, x.IsDefault, x.BadgeColor, (int?)x.LegacyLevel)));
    }
}
