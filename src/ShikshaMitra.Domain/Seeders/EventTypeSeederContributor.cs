using System.Threading.Tasks;
using ShikshaMitra.Communication.Settings;
using ShikshaMitra.HR.Calendar.Events;
using ShikshaMitra.HR.Calendar.EventTypes;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Seeders;

/// <summary>
/// Seeds the Meeting event type independently for each tenant.
/// </summary>
public class EventTypeSeederContributor(
    ICurrentTenant currentTenant,
    IEventTypeRepository eventTypes,
    IDataFilter dataFilter,
    IGuidGenerator guidGenerator) : IDataSeedContributor, ITransientDependency
{
    public async Task SeedAsync(DataSeedContext context)
    {
        var tenantId = context.TenantId;
        using var tenant = currentTenant.Change(tenantId);
        var name = EventTypeNames.MeetingEvent;
        var nameKey = CommunicationSettingRules.Key(name);
        using (dataFilter.Disable<ISoftDelete>())
        {
            if (await eventTypes.AnyAsync(type => type.TenantId == tenantId
                    && (type.IsMeeting || type.NormalizedName == nameKey)))
            {
                return;
            }
        }

        var meeting = new EventType(guidGenerator.Create(), tenantId, name, "#1E88E5",
            "Default meeting event type - uses Meeting Date field")
        {
            IsDefault = !await eventTypes.AnyAsync(type => type.TenantId == tenantId && type.IsActive && type.IsMeeting)
        };
        await eventTypes.InsertAsync(meeting, autoSave: true);
    }
}
