using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Portal;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport.Notifications;

[RemoteService(false), ExposeServices(typeof(INotificationRuntimeRecipientResolver))]
public sealed class TransportNotificationGuardianResolver(ICurrentTenant tenant, IAcademicNotificationRecipientProjection projection)
	: INotificationRuntimeRecipientResolver, ITransientDependency
{
	private const CommunicationChannelType Channel = CommunicationChannelType.InApp;

	public bool Supports(string eventKey) => TransportNotificationEventKeys.Contains(eventKey) && !TransportNotificationEventKeys.IsStaffEvent(eventKey);

	public async Task<IReadOnlyList<NotificationRuntimeRecipient>> ResolveAsync(NotificationCurrentSource source, CancellationToken cancellationToken)
	{
		if (tenant.Id is not Guid tenantId || tenantId != source.TenantId || !Supports(source.Definition.EventKey)) return [];
		var selected = source.CapturedRecipients.Intersect(source.CurrentRecipients).ToArray();
		var includeStudent = source.Runtime.Configuration.IncludeStudentAccount &&
			TransportNotificationEventKeys.SupportsStudentAccount(source.Definition.EventKey) &&
			source.Definition.RecipientSelectors.Contains("StudentAccount");
		var policy = new AcademicNotificationRecipientPolicy(NotificationGuardianMode.PrimaryOnly, [], includeStudent);
		string[] selectors = includeStudent ? ["PrimaryGuardian", "StudentAccount"] : ["PrimaryGuardian"];
		var candidates = (await projection.LoadAsync(tenantId, selected, cancellationToken)).Students.ToDictionary(x => x.Student.Id);
		var results = new List<NotificationRuntimeRecipient>();
		foreach (var reference in source.CapturedRecipients)
		{
			if (!selected.Contains(reference) || reference.StudentId is not Guid studentId ||
				!candidates.TryGetValue(studentId, out var child) || child.Student.Status != StudentLifeCycleStatusEnum.Enrolled)
			{
				results.Add(new(reference, new("Guardian", reference.StudentId), Channel, NotificationErrorCodes.RecipientIneligible));
				if (includeStudent) results.Add(new(reference, new("StudentAccount", reference.StudentId), Channel, NotificationErrorCodes.RecipientIneligible));
				continue;
			}

			foreach (var resolved in AcademicNotificationFamilyRecipients.ResolveRuntime(child, tenantId, policy, [Channel], selectors))
			{
				var account = child.Accounts.FirstOrDefault(x => x.User.Id == resolved.Recipient.UserId)?.User;
				results.Add(resolved.IsEligible && account != null && StudentPortalAccessService.IsVerifiedAccount(account)
					? resolved : new(reference, resolved.Recipient, Channel, resolved.ExclusionCode ?? NotificationErrorCodes.RecipientIneligible));
			}
		}
		return results;
	}
}
