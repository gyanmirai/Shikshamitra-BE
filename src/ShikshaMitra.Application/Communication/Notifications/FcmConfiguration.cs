using System;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Configuration;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Communication.Notifications;

internal sealed record FcmSettings(string ProjectId, string CredentialPath, string? CredentialJson = null)
{
	public override string ToString() => nameof(FcmSettings);
}

public sealed class FcmConfiguration(IConfiguration configuration) : ITransientDependency
{
	internal FcmSettings? Read(Guid tenantId, Guid userId, string eventKey)
	{
		var section = configuration.GetSection("Notifications:MobilePush");
		if (NotificationQueueWorkerConfiguration.IsPilotConfigured(configuration) ||
			!bool.TryParse(section["Enabled"], out var enabled) || !enabled) return null;
		var project = section["ProjectId"];
		var credentialJson = section["CredentialJson"];
		var path = section["CredentialPath"] ?? configuration["GOOGLE_APPLICATION_CREDENTIALS"];
		if (string.IsNullOrWhiteSpace(project) || project.Length > 64 ||
			project.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-') ||
			(string.IsNullOrWhiteSpace(credentialJson) && (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path)))) return null;
		var tenants = section.GetSection("TenantIds").GetChildren().Select(x => x.Value).ToArray();
		var recipients = section.GetSection("RecipientUserIds").GetChildren().Select(x => x.Value).ToArray();
		var events = section.GetSection("EventKeys").GetChildren().Select(x => x.Value).ToArray();
		var allEvents = section["AllEvents"] == null ? events.Length == 0 : bool.TryParse(section["AllEvents"], out var configuredAll) && configuredAll;
		if (tenants.Length > 0 && !tenants.Any(x => Guid.TryParse(x, out var id) && id == tenantId) ||
			recipients.Length > 0 && !recipients.Any(x => Guid.TryParse(x, out var id) && id == userId) ||
			!allEvents && !events.Contains(eventKey, StringComparer.Ordinal)) return null;
		return new(project, path ?? string.Empty, string.IsNullOrWhiteSpace(credentialJson) ? null : credentialJson);
	}
}
