using System;

namespace ShikshaMitra.Application.Contracts.Communication.Settings;

public class CommunicationSettingInput
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public string? BadgeColor { get; set; }
}

public record CommunicationArchiveInput(string? Reason);

public record CommunicationSettingDto(
    Guid Id, string Name, string? Description, bool IsActive, bool IsDefault,
    string? BadgeColor, bool CanDelete, string? DeleteBlockedReason);

public record CommunicationPriorityOption(
    Guid Id, string Name, bool IsDefault, string? BadgeColor, int? LegacyLevel);
