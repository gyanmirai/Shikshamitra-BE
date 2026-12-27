using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Academic.Notifications;

[RemoteService(false), ExposeServices(typeof(IAcademicNotificationSourceAuthorizer))]
public sealed class SchoolScheduleNotificationSourceAuthorizer(SchoolScheduleAppService schedules,
	ICurrentTenant tenant) : IAcademicNotificationSourceAuthorizer, ITransientDependency
{
	public IReadOnlyCollection<string> EventKeys { get; } = [SchoolScheduleNotificationSource.Event];

	public async Task EnsureCanViewAsync(string eventKey, Guid sourceId, CancellationToken token)
	{
		if (!EventKeys.Contains(eventKey) || sourceId == Guid.Empty || tenant.Id is not Guid tenantId ||
			!await schedules.CanViewNotificationSourceAsync(tenantId, sourceId, token))
			throw new AbpAuthorizationException();
	}

	// Schedule notices are sent only when the saved schedule changes or its reminder is due.
	public Task EnsureCanSendAsync(string eventKey, Guid sourceId, CancellationToken token) => throw new AbpAuthorizationException();
}
