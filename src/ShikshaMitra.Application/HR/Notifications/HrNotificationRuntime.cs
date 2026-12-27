using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Notifications;

/// <summary>HR adapters also participate in the shared notification pipeline and background workers.</summary>
public interface IHrNotificationSource : INotificationSourceAdapter { }

/// <summary>
/// Compose the shared capture pipeline with the HR catalogue only. Resolving all module catalogues
/// constructs unrelated source adapters and schedulers while a payroll or leave write holds the school lock.
/// Neither the writer nor the default publisher owns the caller's transaction.
/// </summary>
[RemoteService(false)]
public sealed class HrNotificationRuntime(NotificationModuleFactory factory, HrNotificationCatalogue catalogue,
	IEnumerable<IHrNotificationSource> sources) : IScopedDependency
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
