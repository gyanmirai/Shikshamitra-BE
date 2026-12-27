using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Notifications;

/// <summary>
/// Use the HR catalogue for transactional capture and resolve only the selected source
/// through the shared deferred routes. The caller owns the transaction.
/// </summary>
[RemoteService(false)]
public sealed class HrNotificationRuntime(NotificationModuleFactory factory, HrNotificationCatalogue catalogue,
	IEnumerable<INotificationSourceAdapter> sources) : IScopedDependency
{
	private INotificationIntentWriter? writer;

	internal Task PublishDefaultsAsync(IReadOnlyCollection<NotificationEventDefinition> missing, DateTimeOffset now,
		CancellationToken cancellationToken) => factory.PublishDefaultsAsync(catalogue, missing, now, cancellationToken);

	internal Task<Guid?> WriteAsync(NotificationEventInput input, CancellationToken cancellationToken)
	{
		writer ??= factory.CreateWriter(catalogue, sources);
		return writer.WriteAsync(input, cancellationToken);
	}
}
