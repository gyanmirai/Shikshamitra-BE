using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Notifications;

/// <summary>Builds the shared source snapshot from the few HR facts a notification may carry.</summary>
public sealed class HrNotificationSnapshots(ICurrentTenant tenant, ITenantStore tenants, HrNotificationCatalogue catalogue) : ITransientDependency
{
	internal async Task<NotificationSourceSnapshot> CreateAsync(NotificationIntentContext context, IReadOnlyCollection<Guid> users,
		string link, IReadOnlyDictionary<string, string> facts, DateTimeOffset? expiresAt = null,
		IReadOnlyDictionary<Guid, string>? personalLinks = null)
	{
		if (tenant.Id != context.TenantId || users.Count == 0) return Unavailable(context);
		var school = tenant.Name ?? (await tenants.FindAsync(context.TenantId))?.Name;
		if (string.IsNullOrWhiteSpace(school)) return Unavailable(context);
		// Templates refuse a value the event does not declare, so shared sources may offer more than one event needs.
		var declared = catalogue.Get(context.EventKey).Variables.Select(x => x.Key).ToHashSet();
		var variables = facts.Where(x => declared.Contains(x.Key)).ToDictionary(x => x.Key, x => new NotificationVariableValueDto(NotificationVariableType.Text, x.Value));
		variables["school_name"] = new(NotificationVariableType.Text, school);
		var selector = HrNotificationEventKeys.SelectorFor(context.EventKey)!;
		var recipients = users.Distinct().ToDictionary(id => id, id => new NotificationRecipientRefDto(selector, UserId: id));
		var roster = recipients.Values.ToArray();
		var overrides = personalLinks?.Where(x => recipients.ContainsKey(x.Key))
			.Select(x => new NotificationSourceRecipientContentDto(recipients[x.Key], variables, x.Value)).ToArray();
		return new(true, null, context.SourceRevision, link, variables, roster, expiresAt,
			[new(new NotificationSourceScopeDto(), roster)], overrides is { Length: > 0 } ? overrides : null);
	}

	internal static NotificationSourceSnapshot Unavailable(NotificationIntentContext context) =>
		new(false, NotificationErrorCodes.SourceUnavailable, context.SourceRevision, null,
			new Dictionary<string, NotificationVariableValueDto>(), []);

	internal static string PersonName(params string?[] parts)
	{
		var name = string.Join(' ', parts.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()));
		return name.Length == 0 ? "A staff member" : name;
	}

	internal static string Date(DateOnly date) => date.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

	internal static string Dates(DateOnly start, DateOnly end) => start == end ? Date(start) : $"{Date(start)} to {Date(end)}";

	/// <param name="month">Payroll month in yyyy-MM form.</param>
	internal static string Month(string month) =>
		DateOnly.ParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("MMMM yyyy", CultureInfo.InvariantCulture);
}
