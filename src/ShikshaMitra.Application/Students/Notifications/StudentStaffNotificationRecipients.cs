using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Students.Notifications;

[RemoteService(false), DisableAuditing, ExposeServices(typeof(INotificationRuntimeRecipientResolver))]
public sealed class StudentStaffNotificationRecipients(ICurrentTenant tenant, IAcademicNotificationRecipientProjection projection)
	: INotificationRuntimeRecipientResolver, ITransientDependency
{
	public bool Supports(string eventKey) => StudentNotificationEventKeys.IsFixedStaffDue(eventKey) || StudentNotificationEventKeys.IsLifecycleEvent(eventKey);

	public async Task<IReadOnlyList<NotificationRuntimeRecipient>> ResolveAsync(NotificationCurrentSource source, CancellationToken token)
	{
		if (source.TenantId == Guid.Empty || source.TenantId != tenant.Id || !Supports(source.Definition.EventKey))
			throw new AbpAuthorizationException();
		var current = source.CurrentRecipients.ToHashSet();
		var staff = current.Count == 0 ? [] : (await projection.LoadAsync(source.TenantId, source.CurrentRecipients, token)).Staff;
		var accounts = staff.ToDictionary(x => ((Guid?)x.UserId, x.EmployeeId));
		return source.CapturedRecipients.Select(recipient =>
		{
			const CommunicationChannelType channel = CommunicationChannelType.InApp;
			if (!current.Contains(recipient))
				return new NotificationRuntimeRecipient(recipient, recipient, channel, source.ExclusionCode ?? NotificationErrorCodes.RecipientIneligible);
			var staffMember = accounts.GetValueOrDefault((recipient.UserId, recipient.EmployeeId));
			if (staffMember is not { IsActive: true })
				return new NotificationRuntimeRecipient(recipient, recipient, channel, "StaffAccountInactive");
			var revision = AcademicNotificationRecipientRevision.ForStaff(staffMember);
			if (source.Definition.EventKey == StudentNotificationEventKeys.LowAttendanceDigest)
				revision += ":" + source.Snapshot?.Variables.GetValueOrDefault("student_count")?.Value;
			return new NotificationRuntimeRecipient(recipient, recipient, channel, null, revision,
				staffMember.UserId.ToString("N"), staffMember.DisplayName);
		}).ToArray();
	}
}
