using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;

namespace ShikshaMitra.HR.Notifications;

public interface IHrNotificationSettingsAppService : IApplicationService
{
	Task<HrNotificationSettingsDto> GetAsync(CancellationToken cancellationToken);
	Task<HrNotificationSettingsDto> SaveChangesAsync(SaveHrNotificationSettingsDto input, CancellationToken cancellationToken);
	Task<HrNotificationEventSettingDto> SaveAsync(string eventKey, SaveHrNotificationEventSettingDto input, CancellationToken cancellationToken);
}

/// <param name="IsDeliveryAvailable">False while delivery is switched off for the platform or paused for the school.</param>
/// <param name="IsEmailConfigured">False until the school has an enabled email provider.</param>
public sealed record HrNotificationSettingsDto(IReadOnlyList<HrNotificationEventSettingDto> Events,
	bool IsDeliveryAvailable, bool IsEmailConfigured);

/// <param name="ConcurrencyStamp">Empty until the school's default for this event has been stored.</param>
public sealed record HrNotificationEventSettingDto(string EventKey, string Category, bool SupportsEmail,
	bool Enabled, bool EmailEnabled, string? ConcurrencyStamp, bool IsRemoved, string SampleSubject, string SampleMessage);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveHrNotificationSettingsDto([property: JsonRequired] HrNotificationChangeDto[] Changes);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HrNotificationChangeDto([property: JsonRequired] string EventKey, [property: JsonRequired] bool Enabled,
	[property: JsonRequired] bool EmailEnabled, [StringLength(ConcurrencyStampConsts.MaxLength)] string? ConcurrencyStamp);

// Both choices are required, so a request that leaves one out cannot switch it off by accident.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveHrNotificationEventSettingDto([property: JsonRequired] bool Enabled, [property: JsonRequired] bool EmailEnabled,
	[StringLength(ConcurrencyStampConsts.MaxLength)] string? ConcurrencyStamp);
