using System;
using Volo.Abp.Domain.Entities.Auditing;

namespace ShikshaMitra.Communication.Settings;

public class CommunicationPriority : FullAuditedAggregateRoot<Guid>, ICommunicationSetting
{
    public Guid? TenantId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string NormalizedName { get; set; } = string.Empty;
    public string? Description { get; private set; }
    public bool IsActive { get; set; } = true;
    public bool IsDefault { get; set; }
    public bool HasBeenUsed { get; set; }
    public string? BadgeColor { get; private set; }
    public CommunicationImportanceLevel? LegacyLevel { get; private set; }

    protected CommunicationPriority()
    {
    }

    public CommunicationPriority(Guid id, Guid tenantId, string name, string? description,
        string? badgeColor, CommunicationImportanceLevel? legacyLevel = null) : base(id)
    {
        TenantId = tenantId;
        LegacyLevel = legacyLevel;
        Update(name, description, badgeColor);
    }

    public void Update(string name, string? description, string? badgeColor)
    {
        Name = name;
        NormalizedName = CommunicationSettingRules.Key(name);
        Description = description;
        BadgeColor = badgeColor;
    }
}
