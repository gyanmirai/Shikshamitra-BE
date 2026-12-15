using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Finance.Mobile;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Portal;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using IdentityUser = Volo.Abp.Identity.IdentityUser;

namespace ShikshaMitra.Finance.Notifications;

[RemoteService(false), ExposeServices(typeof(INotificationRuntimeRecipientResolver))]
public sealed class FinanceNotificationGuardianResolver(ICurrentTenant tenant, IAcademicNotificationRecipientProjection projection,
	IUserClaimsPrincipalFactory<IdentityUser> principals, ICurrentPrincipalAccessor currentPrincipal,
	MobileFinanceAccessService financeAccess) : INotificationRuntimeRecipientResolver, ITransientDependency
{
	private const CommunicationChannelType Channel = CommunicationChannelType.InApp;
	private static readonly AcademicNotificationRecipientPolicy Primary = new(NotificationGuardianMode.PrimaryOnly, [], false);

	public bool Supports(string eventKey) => FinanceNotificationEventKeys.IsFeeReminder(eventKey) ||
		FinanceNotificationEventKeys.IsPaymentEvent(eventKey) || FinanceAuditNotificationEvents.Find(eventKey) is { StaffOnly: false };

	public async Task<IReadOnlyList<NotificationRuntimeRecipient>> ResolveAsync(NotificationCurrentSource source, CancellationToken cancellationToken)
	{
		if (tenant.Id is not Guid tenantId || tenantId != source.TenantId || !Supports(source.Definition.EventKey)) return [];
		var selected = source.CapturedRecipients.Intersect(source.CurrentRecipients).ToArray();
		var candidates = (await projection.LoadAsync(tenantId, selected, cancellationToken)).Students.ToDictionary(x => x.Student.Id);
		var results = new List<NotificationRuntimeRecipient>();
		foreach (var reference in source.CapturedRecipients)
		{
			if (!selected.Contains(reference) || reference.StudentId is not Guid studentId ||
				!candidates.TryGetValue(studentId, out var child) || child.Student.Status != StudentLifeCycleStatusEnum.Enrolled)
			{
				results.Add(new(reference, new("Guardian", reference.StudentId), Channel, NotificationErrorCodes.RecipientIneligible));
				continue;
			}

			foreach (var resolved in AcademicNotificationFamilyRecipients.ResolveRuntime(child, tenantId, Primary, [Channel], ["PrimaryGuardian"]))
			{
				var account = child.Accounts.FirstOrDefault(x => x.User.Id == resolved.Recipient.UserId)?.User;
				var eligible = resolved.IsEligible && account != null && StudentPortalAccessService.IsVerifiedAccount(account) &&
					source.Runtime.SourceScope.AcademicYearId is Guid yearId &&
					await CanReceiveAsync(account, studentId, yearId, source.Definition.EventKey, cancellationToken);
				results.Add(eligible ? resolved : new(reference, resolved.Recipient, Channel,
					resolved.ExclusionCode ?? NotificationErrorCodes.RecipientIneligible));
			}
		}
		return results;
	}

	private async Task<bool> CanReceiveAsync(IdentityUser account, Guid studentId, Guid yearId, string eventKey, CancellationToken cancellationToken)
	{
		using var principal = currentPrincipal.Change(await principals.CreateAsync(account));
		try
		{
			await financeAccess.RequireAsync(studentId, yearId, guardianOnly: true, permission: RequiredPermission(eventKey),
				cancellationToken: cancellationToken);
			return true;
		}
		catch (AbpAuthorizationException)
		{
			return false;
		}
	}

	internal static string RequiredPermission(string eventKey) => FinanceAuditNotificationEvents.Find(eventKey)?.ViewPermission ??
		(eventKey == FinanceNotificationEventKeys.ReceiptIssued ? MobileFinancePermissions.ViewReceipts : MobileFinancePermissions.View);
}
