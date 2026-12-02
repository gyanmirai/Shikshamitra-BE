using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Students.Notifications;

public sealed class StudentNotificationRulePairing(IRepository<NotificationRule, Guid> rules, IAsyncQueryableExecuter queries,
	StudentNotificationCatalogue catalogue, NotificationRuleConfigurationCodec codec, AcademicNotificationRuleTemplates templates)
	: ITransientDependency
{
	private const string Recorded = StudentNotificationEventKeys.AbsenceRecorded;
	private const string Updated = StudentNotificationEventKeys.AbsenceUpdated;

	internal static bool AppliesTo(string eventKey) => eventKey is Recorded or Updated;

	internal async Task EnsureAsync(Guid tenantId, string eventKey, NotificationRuleScope scope, bool enabled,
		CancellationToken cancellationToken)
	{
		if (eventKey is not (Recorded or Updated) || (eventKey == Recorded && !enabled) || (eventKey == Updated && enabled)) return;

		var rows = await queries.ToListAsync((await rules.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted &&
			(x.EventKey == Recorded || x.EventKey == Updated)), cancellationToken);
		var configured = rows.ToDictionary(x => (x.EventKey, x.ScopeKey), x => x.IsEnabled);
		configured[(eventKey, scope.Key)] = enabled;

		var affected = configured.Keys.Select(x => x.ScopeKey).Distinct(StringComparer.Ordinal)
			.Where(key => (key == scope.Key || key.StartsWith(scope.Key + "/", StringComparison.Ordinal)) &&
				FindEnabledScope(configured, Recorded, key) != null);
		var correctionScopes = affected.Select(key => FindEnabledScope(configured, Updated, key)).Distinct(StringComparer.Ordinal).ToArray();
		if (correctionScopes.Contains(null)) throw CorrectionRequired();
		if (eventKey != Recorded) return;

		var definition = catalogue.Get(Updated);
		foreach (var correction in rows.Where(x => x.EventKey == Updated && correctionScopes.Contains(x.ScopeKey)))
		{
			var correctionScope = NotificationRuleScope.Create(correction.AcademicYearId, correction.BoardId, correction.MediumId,
				correction.ClassId, correction.DivisionId);
			try
			{
				await templates.EnsureAsync(tenantId, correctionScope, definition, codec.Deserialize(correction.ConfigurationJson, definition),
					enabled: true, cancellationToken);
			}
			catch (BusinessException error) when (error.Code is NotificationErrorCodes.TemplateInvalid or NotificationErrorCodes.RuleConfigurationInvalid)
			{
				throw CorrectionRequired();
			}
		}
	}

	private static string? FindEnabledScope(IReadOnlyDictionary<(string EventKey, string ScopeKey), bool> rules, string eventKey, string scopeKey)
	{
		while (true)
		{
			if (rules.TryGetValue((eventKey, scopeKey), out var enabled)) return enabled ? scopeKey : null;
			var separator = scopeKey.LastIndexOf('/');
			if (separator < 0) return null;
			scopeKey = scopeKey[..separator];
		}
	}

	private static BusinessException CorrectionRequired() =>
		new BusinessException(NotificationErrorCodes.RuleConfigurationInvalid).WithData("RequiredEventKey", Updated);
}
