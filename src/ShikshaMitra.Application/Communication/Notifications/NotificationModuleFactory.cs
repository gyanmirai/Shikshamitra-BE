using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Communication.Notifications;

/// <summary>
/// Bind the standard notification services to a single module catalogue for transactional event capture.
/// Source adapters and schedulers for other modules are only needed on the cross-module paths.
/// </summary>
[RemoteService(false)]
public sealed class NotificationModuleFactory(IServiceProvider services, IConfiguration configuration) : ITransientDependency
{
	internal Task PublishDefaultsAsync(INotificationEventDefinitionProvider catalogue,
		IReadOnlyCollection<NotificationEventDefinition> missing, DateTimeOffset now, CancellationToken cancellationToken)
	{
		var validator = new NotificationTemplateVariableValidator([catalogue], configuration);
		var templates = ActivatorUtilities.CreateInstance<NotificationTemplateRevisionService>(services, validator);
		return templates.PublishDefaultsAsync(missing, now, cancellationToken);
	}

	internal INotificationIntentWriter CreateWriter(INotificationEventDefinitionProvider catalogue,
		IEnumerable<INotificationSourceAdapter> sources)
	{
		var planner = ActivatorUtilities.CreateInstance<NotificationIntentCapturePlanner>(services,
			new INotificationEventDefinitionProvider[] { catalogue }, sources);
		return ActivatorUtilities.CreateInstance<NotificationIntentWriter>(services, planner);
	}
}
