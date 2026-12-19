using System;
using ShikshaMitra.HR.Calendar.Events;
using Volo.Abp.Domain.Entities.Auditing;
using ShikshaMitra.Communication.Settings;

namespace ShikshaMitra.HR.Calendar.EventTypes;

public class EventType : FullAuditedAggregateRoot<Guid>, ICommunicationSetting
{
    public string NormalizedName { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public bool IsDefault { get; set; }
    public bool HasBeenUsed { get; set; }

    public Guid? TenantId { get; private set; }

    public string Name { get; set; } = string.Empty;

    public string Color { get; set; } = string.Empty;

    public string? Description { get; set; }

    public bool IsMeeting { get; private set; }

    protected EventType() { }

    internal EventType(Guid id, Guid? tenantId, string name, string color, string? description = null, bool? isMeeting = null) : base(id)
    {
        TenantId = tenantId;
        Name = name ?? throw new ArgumentNullException(nameof(name));
        IsMeeting = isMeeting ?? string.Equals(name, EventTypeNames.MeetingEvent, StringComparison.OrdinalIgnoreCase);
        NormalizedName = CommunicationSettingRules.Key(Name);
        Color = color ?? throw new ArgumentNullException(nameof(color));
        Description = description;
    }

    public static EventType Create(Guid? tenantId, string name, string color, string? description = null, bool? isMeeting = null)
    {
        return new EventType(Guid.NewGuid(), tenantId, name, color, description, isMeeting);
    }

    public void Update(string? name = null, string? color = null, string? description = null)
    {
        if (!string.IsNullOrWhiteSpace(name))
            UpdateSettingDetails(name, Description);

        if (!string.IsNullOrWhiteSpace(color))
            Color = color;

        if (description != null)
            Description = description;
    }

    public void UpdateSettingDetails(string name, string? description)
    {
        Name = name;
        NormalizedName = CommunicationSettingRules.Key(name);
        Description = description;
    }
}
