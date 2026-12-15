using System;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Settings;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Seeders;

public class CommunicationPrioritySeederContributor(
    IRepository<CommunicationPriority, Guid> priorities, ICurrentTenant currentTenant,
    IGuidGenerator guids) : IDataSeedContributor, ITransientDependency
{
    public async Task SeedAsync(DataSeedContext context)
    {
        if (context.TenantId is not Guid tenantId) return;

        using (currentTenant.Change(tenantId))
        {
            if (await priorities.AnyAsync(x => x.TenantId == tenantId)) return;

            var entries = new[]
            {
                new CommunicationPriority(guids.Create(), tenantId, "Normal", null, "neutral",
                    CommunicationImportanceLevel.Normal) { IsDefault = true },
                new CommunicationPriority(guids.Create(), tenantId, "Urgent", null, "amber",
                    CommunicationImportanceLevel.Urgent),
                new CommunicationPriority(guids.Create(), tenantId, "Critical", null, "red",
                    CommunicationImportanceLevel.Critical)
            };
            await priorities.InsertManyAsync(entries);
        }
    }
}
