using System;
using System.Linq;
using System.Net.Mail;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Timing;
using Volo.Abp.Uow;
using Volo.Abp.Users;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Notification;

namespace ShikshaMitra.HR.Notifications;

[RemoteService(false), Authorize(Permission.View)]
public class HrNotificationTestEmailAppService(HrNotificationAccess access, IConfiguration configuration,
	IRepository<IdentityUser, Guid> users, NotificationEmailRoute route, NotificationDispatchPolicy policy,
	INotificationPersonalWriteLock writeLock, IRepository<CommunicationCampaign, Guid> campaigns,
	IUnitOfWorkManager units, IClock clock, SmtpNotificationChannelSender sender)
	: ApplicationService, IHrNotificationTestEmailAppService
{
	private const string Source = "HR.TestEmail";
	private const CommunicationChannelType Email = CommunicationChannelType.Email;
	private const int SchoolLimit = 5;

	[Authorize(Permission.Add)]
	public virtual async Task<HrTestEmailResult> SendAsync(HrTestEmailInput input, CancellationToken cancellationToken)
	{
		var school = await access.RequireSchoolAsync();
		var actor = CurrentUser.GetId();
		if (input.RequestId == Guid.Empty) throw new BusinessException(NotificationErrorCodes.RuleConfigurationInvalid);

		// Hold the school lock only until the one-shot receipt is durable. A crash or an
		// unconfirmed provider response must never cause an automatic second send.
		NotificationChannelSendRequest request;
		using (var reservation = units.Begin(requiresNew: true, isTransactional: true))
		{
			await writeLock.AcquireAsync(["hr-test-email"], cancellationToken);
			var now = new DateTimeOffset(clock.Now.ToUniversalTime());
			var previous = await CheckLimitAsync(school, actor, input.RequestId, now, cancellationToken);
			if (previous != null) return previous;
			if (!NotificationQueueWorkerConfiguration.IsEnabled(configuration) ||
				NotificationQueueWorkerConfiguration.IsSchoolPaused(configuration, school) ||
				NotificationQueueWorkerConfiguration.ReadPausedChannels(configuration, school).Contains(Email))
				return new("paused");

			var provider = await route.FindAsync(cancellationToken);
			if (provider == null) return new("unavailable");
			var user = await users.FindAsync(actor, cancellationToken: cancellationToken);
			if (user == null || user.TenantId != school || user.IsDeleted || !user.IsActive || user.LockoutEnabled && user.LockoutEnd > now)
				return new("ineligible");
			if (!user.EmailConfirmed || !MailAddress.TryCreate(user.Email, out var address) || address.Address != user.Email)
				return new("emailUnverified");
			if (!await CanSendAsync(school, actor, address.Address, provider.ConsentRequired, now, cancellationToken))
				return new("ineligible");

			var operation = new CommunicationCampaign(GuidGenerator.Create(), school)
			{
				SourceModule = CommunicationSourceModule.HR, CampaignType = NotificationCampaignTypes.HR,
				SourceEntityType = Source, SourceEntityId = actor, SourceReference = input.RequestId.ToString("N"),
				Title = "HR test email", Status = CommunicationCampaignStatus.Sending, CreationTime = now.UtcDateTime,
				ChannelsJson = NotificationRuntimeJson.Serialize(new[] { Email }, NotificationErrorCodes.RuntimeSnapshotInvalid),
				RecipientCount = 1, EligibleRecipientCount = 1
			};
			await campaigns.InsertAsync(operation, cancellationToken: cancellationToken);
			await reservation.CompleteAsync(cancellationToken);
			request = new(operation.Id, operation.Id.ToString("N"), provider.Id, Email, address.Address,
				"[Test] HR notifications", "<p>This test confirms that you can receive HR email at your school login address.</p>",
				null, "en", 1);
		}

		var response = await sender.SendAsync(request, cancellationToken);
		if (response.Acceptance == NotificationProviderAcceptance.UnknownAcceptance) return new("uncertain");

		// Even if the browser disconnects, retain the known outcome for a replay.
		using var result = units.Begin(requiresNew: true, isTransactional: true);
		var receipt = await campaigns.GetAsync(request.DispatchId, cancellationToken: CancellationToken.None);
		var accepted = response.Acceptance == NotificationProviderAcceptance.Accepted;
		receipt.Status = accepted ? CommunicationCampaignStatus.Sent : CommunicationCampaignStatus.Failed;
		receipt.FailedCount = accepted ? 0 : 1;
		await campaigns.UpdateAsync(receipt, cancellationToken: CancellationToken.None);
		await result.CompleteAsync(CancellationToken.None);
		return Outcome(receipt.Status);
	}

	private async Task<HrTestEmailResult?> CheckLimitAsync(Guid school, Guid actor, Guid requestId, DateTimeOffset now,
		CancellationToken token)
	{
		var source = (await campaigns.GetQueryableAsync()).Where(x => x.TenantId == school && !x.IsDeleted && x.SourceModule == CommunicationSourceModule.HR &&
			x.CampaignType == NotificationCampaignTypes.HR && x.SourceEntityType == Source);
		var reference = requestId.ToString("N");
		var previous = await AsyncExecuter.FirstOrDefaultAsync(source.Where(x => x.SourceEntityId == actor &&
			x.SourceReference == reference).Select(x => new { x.Status }), token);
		if (previous != null) return Outcome(previous.Status);

		var window = now.UtcDateTime.AddMinutes(-15);
		var recent = await AsyncExecuter.ToListAsync(source.Where(x => x.CreationTime > window)
			.Select(x => new { x.SourceEntityId, x.CreationTime }).Take(SchoolLimit), token);
		return recent.Count >= SchoolLimit || recent.Any(x => x.SourceEntityId == actor && x.CreationTime > now.UtcDateTime.AddMinutes(-1))
			? new("rateLimited") : null;
	}

	private static HrTestEmailResult Outcome(CommunicationCampaignStatus status) => new(status switch
	{
		CommunicationCampaignStatus.Sent => "accepted",
		CommunicationCampaignStatus.Failed => "rejected",
		_ => "uncertain"
	});

	private async Task<bool> CanSendAsync(Guid school, Guid actor, string address, bool requiresConsent,
		DateTimeOffset now, CancellationToken token)
	{
		// A synthetic test has no business record. Apply the shared consent and
		// preference checks without impersonating a payroll or leave event.
		var account = new NotificationRecipientRefDto("Staff", UserId: actor);
		var definition = new NotificationEventDefinition(Source, "TestEmail", Source, Source, 1,
			NotificationTriggerType.Change, NotificationDeliveryProfile.Private, ["Staff"], [Email], [], []);
		var options = new NotificationRuleRuntimeConfiguration(1, NotificationGuardianMode.PrimaryOnly, [], false,
			["Staff"], [Email], [], NotificationRuleTimingConfiguration.Default with { QuietHoursEnabled = false }, "en");
		var source = new NotificationCurrentSource(school, definition, new(1, new(), options),
			[account], [account], null, now.AddMinutes(1), null);
		var decision = await policy.EvaluatePreviewAsync(source, [new(account, account, Email, null, destination: address)],
			now, now, requiresConsent, token);
		return decision.ExclusionCode == null && decision.Recipients is [{ ExclusionCode: null, DueAt: { } due }] && due <= now;
	}
}
