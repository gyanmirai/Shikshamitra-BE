using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ShikshaMitra.Application.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Settings;
using Shouldly;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SettingManagement;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Communication;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Communication)]
public class AnnouncementLifecycleApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private string ScopedUrl(string suffix = "") => $"/api/announcements{suffix}?academicYearId={Factory.SeededAcademicYearId}";

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Detail_Counts_Unique_Delivery_Destinations_And_Actual_Inbox_Receipts()
	{
		var id = Guid.NewGuid();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var now = DateTimeOffset.UtcNow;
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			await services.GetRequiredService<IRepository<CommunicationCampaign, Guid>>()
				.InsertAsync(new CommunicationCampaign(id, tenantId)
				{
					AcademicYearId = Factory.SeededAcademicYearId, CampaignType = "Announcement", Title = "Receipt totals",
					Status = CommunicationCampaignStatus.PartiallyFailed, RecipientCount = 5, PublishedAt = now,
					ScheduledAt = now, DueAt = now.AddHours(1), RequiresAcknowledgement = true
				});
			var inbox = services.GetRequiredService<IRepository<NotificationInboxItem, Guid>>();
			var read = NotificationInboxItem.ForAnnouncement(Guid.NewGuid(), tenantId, Guid.NewGuid(), id, "Notice", "Message", null, null);
			read.MarkRead(now);
			var acknowledged = NotificationInboxItem.ForAnnouncement(Guid.NewGuid(), tenantId, Guid.NewGuid(), id, "Notice", "Message", null, null);
			acknowledged.Acknowledge(now);
			await inbox.InsertAsync(read);
			await inbox.InsertAsync(acknowledged);
			await inbox.InsertAsync(NotificationInboxItem.ForAnnouncement(Guid.NewGuid(), tenantId, Guid.NewGuid(), id, "Notice", "Message", null, null));
			var attempts = services.GetRequiredService<IRepository<DeliveryAttempt, Guid>>();
			foreach (var (destination, status) in new[]
			{
				("first@example.test", CommunicationDeliveryStatus.Sent),
				("FIRST@example.test", CommunicationDeliveryStatus.Delivered),
				("second@example.test", CommunicationDeliveryStatus.Delivered),
				("queued@example.test", CommunicationDeliveryStatus.Queued),
				("failed@example.test", CommunicationDeliveryStatus.Failed)
			})
				await attempts.InsertAsync(new DeliveryAttempt(Guid.NewGuid(), tenantId)
				{
					CampaignId = id, Channel = CommunicationChannelType.Email, Destination = destination, Status = status
				});
			await unit.CompleteAsync();
		}

		var detail = await GetAndReadAsync<CommunicationCampaignDto>(ScopedUrl($"/{id}"));
		var receipts = detail.AnnouncementReceiptSummary;
		receipts.ShouldNotBeNull();
		receipts.RecipientCount.ShouldBe(5);
		receipts.InAppSentCount.ShouldBe(3);
		receipts.EmailSentCount.ShouldBe(2);
		receipts.ReadCount.ShouldBe(2);
		receipts.AcknowledgedCount.ShouldBe(1);
	}

	[Theory]
	[InlineData(CommunicationDeliveryStatus.Sent, false, "Delivered", false)]
	[InlineData(CommunicationDeliveryStatus.Sent, true, "Completed", false)]
	[InlineData(CommunicationDeliveryStatus.Sent, false, "Delivered", true)]
	[InlineData(CommunicationDeliveryStatus.Delivered, false, "Delivered", true)]
	[InlineData(CommunicationDeliveryStatus.Read, false, "Delivered", true)]
	[InlineData(CommunicationDeliveryStatus.Queued, false, "Delivered", false)]
	[InlineData(CommunicationDeliveryStatus.Queued, true, "Completed", true)]
	[InlineData(CommunicationDeliveryStatus.Failed, false, "Delivered", false)]
	[InlineData(CommunicationDeliveryStatus.Failed, true, "Completed", false)]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Mixed_Delivery_Uses_Publish_And_Due_Times_To_Classify_An_Announcement(
		CommunicationDeliveryStatus attemptStatus, bool pastDue, string expectedStatus, bool otherRecipientQueued)
	{
		var title = $"Mixed delivery {Guid.NewGuid():N}";
		var id = Guid.NewGuid();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var now = DateTimeOffset.UtcNow;
		var campaignStatus = otherRecipientQueued ? CommunicationCampaignStatus.Queued : CommunicationCampaignStatus.PartiallyFailed;
		var failedCount = otherRecipientQueued ? 0 : 1;
		var queuedCount = (otherRecipientQueued ? 1 : 0) + (attemptStatus == CommunicationDeliveryStatus.Queued ? 1 : 0);
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			await services.GetRequiredService<IRepository<CommunicationCampaign, Guid>>()
				.InsertAsync(new CommunicationCampaign(id, tenantId)
				{
					AcademicYearId = Factory.SeededAcademicYearId, CampaignType = "Announcement", Title = title,
					Status = campaignStatus, FailedCount = failedCount,
					QueuedCount = queuedCount,
					ScheduledAt = now.AddMinutes(-10), PublishedAt = now.AddMinutes(-9),
					DueAt = pastDue ? now.AddMinutes(-5) : now.AddMinutes(10)
				});
			var attempts = services.GetRequiredService<IRepository<DeliveryAttempt, Guid>>();
			await attempts.InsertAsync(new DeliveryAttempt(Guid.NewGuid(), tenantId)
			{
				CampaignId = id, Channel = CommunicationChannelType.Email, Status = attemptStatus
			});
			await attempts.InsertAsync(new DeliveryAttempt(Guid.NewGuid(), tenantId)
			{
				CampaignId = id, Channel = CommunicationChannelType.Email,
				Status = otherRecipientQueued ? CommunicationDeliveryStatus.Queued : CommunicationDeliveryStatus.Skipped,
				ErrorCode = otherRecipientQueued ? null : "DESTINATION_MISSING"
			});
			await unit.CompleteAsync();
		}

		var detail = await GetAndReadAsync<CommunicationCampaignDto>(ScopedUrl($"/{id}"));
		detail.AnnouncementStatus.ShouldBe(expectedStatus);
		detail.Status.ShouldBe(campaignStatus);
		detail.FailedCount.ShouldBe(failedCount);
		detail.QueuedCount.ShouldBe(queuedCount);

		var worklist = await GetAndReadAsync<AnnouncementWorklistResult>(
			$"{ScopedUrl("/worklist")}&search={Uri.EscapeDataString(title)}&status={expectedStatus}");
		worklist.Counts[expectedStatus].ShouldBe(1);
		var row = worklist.Items.Single();
		row.Id.ShouldBe(id);
		row.AnnouncementStatus.ShouldBe(expectedStatus);
		worklist.HasCompletedSending.ShouldBe(pastDue && queuedCount > 0);
		row.SendingCount.ShouldBe(queuedCount);
		row.SentCount.ShouldBe(attemptStatus is CommunicationDeliveryStatus.Sent or CommunicationDeliveryStatus.Delivered or CommunicationDeliveryStatus.Read ? 1 : 0);
		row.AnnouncementFailedCount.ShouldBe(2 - row.SendingCount - row.SentCount);
		foreach (var (status, count) in new[] { ("Sending", row.SendingCount), ("Sent", row.SentCount), ("Failed", row.AnnouncementFailedCount) })
		{
			var deliveries = await GetAndReadAsync<Volo.Abp.Application.Dtos.PagedResultDto<AnnouncementDeliveryRowDto>>(
				$"{ScopedUrl($"/{id}/deliveries")}&status={status}");
			deliveries.TotalCount.ShouldBe(count);
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Retrying_A_Completed_Announcement_Does_Not_Resend_Confirmed_Or_Uncertain_Deliveries()
	{
		var id = Guid.NewGuid();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var now = DateTimeOffset.UtcNow;
		var sentId = Guid.NewGuid();
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			await services.GetRequiredService<IRepository<CommunicationCampaign, Guid>>()
				.InsertAsync(new CommunicationCampaign(id, tenantId)
				{
					AcademicYearId = Factory.SeededAcademicYearId, CampaignType = "Announcement", Title = "Retry protection",
					Status = CommunicationCampaignStatus.PartiallyFailed, PublishedAt = now.AddHours(-2), DueAt = now.AddHours(-1)
				});
			var recipient = new CommunicationRecipientSnapshot(Guid.NewGuid(), tenantId)
			{
				CampaignId = id, RecipientType = "Student", DisplayName = "Test recipient"
			};
			await services.GetRequiredService<IRepository<CommunicationRecipientSnapshot, Guid>>().InsertAsync(recipient);
			var attempts = services.GetRequiredService<IRepository<DeliveryAttempt, Guid>>();
			await attempts.InsertAsync(new DeliveryAttempt(sentId, tenantId)
			{
				CampaignId = id, RecipientSnapshotId = recipient.Id, Channel = CommunicationChannelType.InApp,
				Status = CommunicationDeliveryStatus.Delivered
			});
			await attempts.InsertAsync(new DeliveryAttempt(Guid.NewGuid(), tenantId)
			{
				CampaignId = id, RecipientSnapshotId = recipient.Id, Channel = CommunicationChannelType.Email,
				Status = CommunicationDeliveryStatus.UnknownAcceptance
			});
			await unit.CompleteAsync();
		}
		var failed = await GetAndReadAsync<AnnouncementDeliveryListResult>($"{ScopedUrl($"/{id}/deliveries")}&status=Failed");
		failed.RetryableCount.ShouldBe(0);
		failed.Items.Single().CanRetry.ShouldBeFalse();
		(await PostAndReadAsync<int>(ScopedUrl($"/{id}/deliveries/retry"), new AnnouncementRetryRequest { AttemptId = sentId })).ShouldBe(0);
		(await PostAndReadAsync<int>(ScopedUrl($"/{id}/deliveries/retry"), new AnnouncementRetryRequest())).ShouldBe(0);
		var detail = await GetAndReadAsync<CommunicationCampaignDto>(ScopedUrl($"/{id}"));
		detail.AnnouncementStatus.ShouldBe("Completed");
		detail.SentCount.ShouldBe(1);
		detail.AnnouncementFailedCount.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Expired_Email_Automatic_Retry_Preserves_Failure_And_Stale_Jobs_Cannot_Send()
	{
		var id = Guid.NewGuid();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var now = DateTimeOffset.UtcNow;
		var attemptId = Guid.NewGuid();
		var uncertainId = Guid.NewGuid();

		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			await services.GetRequiredService<IRepository<CommunicationCampaign, Guid>>()
				.InsertAsync(new CommunicationCampaign(id, tenantId)
				{
					AcademicYearId = Factory.SeededAcademicYearId, CampaignType = "Announcement", Title = "Expired retry",
					Status = CommunicationCampaignStatus.Queued, PublishedAt = now.AddHours(-2), DueAt = now.AddHours(-1)
				});
			var attempts = services.GetRequiredService<IRepository<DeliveryAttempt, Guid>>();
			var attempt = new DeliveryAttempt(attemptId, tenantId)
			{
				CampaignId = id, Channel = CommunicationChannelType.Email, Destination = "test@example.invalid",
				AttemptNumber = 2, Status = CommunicationDeliveryStatus.Queued, ErrorCode = "SMTP_DAILY_QUOTA_EXCEEDED",
				ErrorMessage = "The school's email provider has reached its daily sending limit."
			};
			attempt.SetProperty("AnnouncementEmailPayload", JsonSerializer.Serialize(
				new AnnouncementEmailDeliveryArgs(tenantId, id, attemptId, "Notice", "Content", null, "en", false), JsonOptions));
			attempt.SetProperty("AnnouncementEmailRetryAt", now.AddMinutes(-10).ToString("O"));
			await attempts.InsertAsync(attempt);
			await attempts.InsertAsync(new DeliveryAttempt(uncertainId, tenantId)
			{
				CampaignId = id, Channel = CommunicationChannelType.Email, Destination = "unknown@example.invalid",
				Status = CommunicationDeliveryStatus.UnknownAcceptance, ErrorCode = "SMTP_SEND_UNCONFIRMED"
			});
			await unit.CompleteAsync();
		}

		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			var app = services.GetRequiredService<CommunicationAppService>();
			// An obsolete job for attempt 1 is ignored, even though attempt 2 is queued.
			await app.DispatchAnnouncementEmailAsync(new AnnouncementEmailDeliveryReference(tenantId, id, attemptId, 1));
			using (var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
			{
				var queued = await services.GetRequiredService<IRepository<DeliveryAttempt, Guid>>().GetAsync(attemptId);
				queued.Status.ShouldBe(CommunicationDeliveryStatus.Queued);
				queued.AttemptNumber.ShouldBe(2);
				await unit.CompleteAsync();
			}
			await app.DispatchAnnouncementEmailAsync(new AnnouncementEmailDeliveryReference(tenantId, id, attemptId, 2));
			await app.DispatchAnnouncementEmailAsync(new AnnouncementEmailDeliveryReference(tenantId, id, attemptId, 2));
			await app.DispatchAnnouncementEmailAsync(new AnnouncementEmailDeliveryReference(tenantId, id, uncertainId));
			using (var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
			{
				var attempts = services.GetRequiredService<IRepository<DeliveryAttempt, Guid>>();
				var expired = await attempts.GetAsync(attemptId);
				expired.Status.ShouldBe(CommunicationDeliveryStatus.Failed);
				expired.ErrorCode.ShouldBe("SMTP_DAILY_QUOTA_EXCEEDED");
				expired.GetProperty<string>("AnnouncementEmailPayload").ShouldBeNull();
				expired.GetProperty<string>("AnnouncementEmailRetryAt").ShouldBeNull();
				var uncertain = await attempts.GetAsync(uncertainId);
				uncertain.Status.ShouldBe(CommunicationDeliveryStatus.UnknownAcceptance);
				await unit.CompleteAsync();
			}
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Definite_Announcement_Email_Rejection_Queues_One_Retry_And_Unknown_Acceptance_Does_Not()
	{
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var userId = Guid.Parse(TestAuthHandler.TestUserId);
		var now = DateTimeOffset.UtcNow;
		var campaignId = Guid.NewGuid();
		var recipientId = Guid.NewGuid();
		var attemptId = Guid.NewGuid();
		var unknownRecipientId = Guid.NewGuid();
		var unknownAttemptId = Guid.NewGuid();
		var gateway = Substitute.For<ICommunicationChannelGateway>();
		gateway.CanHandle(CommunicationChannelType.Email, "SMTP").Returns(true);
		gateway.SendAsync(Arg.Any<CommunicationSendRequest>()).Returns(call =>
		{
			var request = call.Arg<CommunicationSendRequest>();
			return Task.FromResult(request.RecipientSnapshotId == unknownRecipientId
				? new CommunicationSendResult
				{
					Status = CommunicationDeliveryStatus.Failed, ErrorCode = "SMTP_SEND_UNCONFIRMED"
				}
				: request.AttemptNumber == 1
					? new CommunicationSendResult
					{
						Status = CommunicationDeliveryStatus.Failed, ErrorCode = "SMTP_TEMPORARY_REJECTION",
						ErrorMessage = "The provider temporarily declined the message."
					}
					: new CommunicationSendResult { Status = CommunicationDeliveryStatus.Sent, SentAt = now });
		});

		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		var settings = services.GetRequiredService<ISettingManager>();
		var settingName = ShikshaMitraSettingDefinitionProvider.NotificationChannels;
		string? previous;
		using (var unit = units.Begin(requiresNew: true))
		{
			previous = await settings.GetOrNullForTenantAsync(settingName, tenantId, fallback: false);
			await settings.SetForTenantAsync(tenantId, settingName, "[\"Email\"]", forceToSet: true);
			await services.GetRequiredService<IRepository<CommunicationCampaign, Guid>>()
				.InsertAsync(new CommunicationCampaign(campaignId, tenantId)
				{
					AcademicYearId = Factory.SeededAcademicYearId, CampaignType = "Announcement", Title = "Email background retry",
					AudienceDefinitionJson = JsonSerializer.Serialize(new CommunicationAudienceDefinitionDto { UserIds = [userId] }, JsonOptions),
					Status = CommunicationCampaignStatus.Queued, PublishedAt = now.AddMinutes(-1), DueAt = now.AddDays(1)
				});
			var recipients = services.GetRequiredService<IRepository<CommunicationRecipientSnapshot, Guid>>();
			await recipients.InsertAsync(new CommunicationRecipientSnapshot(recipientId, tenantId)
			{
				CampaignId = campaignId, RecipientType = "User", RecipientId = userId, UserId = userId,
				// A staff-requested correction may differ from the original published snapshot.
				Email = "old@example.invalid"
			});
			await recipients.InsertAsync(new CommunicationRecipientSnapshot(unknownRecipientId, tenantId)
			{
				CampaignId = campaignId, RecipientType = "User", Email = "unknown@example.invalid"
			});
			var attempts = services.GetRequiredService<IRepository<DeliveryAttempt, Guid>>();
			foreach (var (id, snapshotId, destination) in new[]
			{
				(attemptId, recipientId, TestAuthHandler.TestEmail),
				(unknownAttemptId, unknownRecipientId, "unknown@example.invalid")
			})
			{
				var attempt = new DeliveryAttempt(id, tenantId)
				{
					CampaignId = campaignId, RecipientSnapshotId = snapshotId, Channel = CommunicationChannelType.Email,
					ProviderName = "SMTP", Destination = destination, Status = CommunicationDeliveryStatus.Queued
				};
				attempt.SetProperty("AnnouncementEmailPayload", JsonSerializer.Serialize(
					new AnnouncementEmailDeliveryArgs(tenantId, campaignId, id, "Notice", "Message", null, "en", false, userId), JsonOptions));
				await attempts.InsertAsync(attempt);
			}
			await unit.CompleteAsync();
		}
		try
		{
			var app = ActivatorUtilities.CreateInstance<CommunicationAppService>(services,
				(IEnumerable<ICommunicationChannelGateway>)[gateway]);
			app.LazyServiceProvider = services.GetRequiredService<CommunicationAppService>().LazyServiceProvider;
			var firstReference = new AnnouncementEmailDeliveryReference(tenantId, campaignId, attemptId);
			await app.DispatchAnnouncementEmailAsync(firstReference);
			await app.DispatchAnnouncementEmailAsync(firstReference); // Obsolete generation cannot submit again.
			await app.DispatchAnnouncementEmailAsync(new AnnouncementEmailDeliveryReference(tenantId, campaignId, unknownAttemptId));

			AnnouncementEmailDeliveryReference retry;
			using (var unit = units.Begin(requiresNew: true))
			{
				var attempts = services.GetRequiredService<IRepository<DeliveryAttempt, Guid>>();
				var pending = await attempts.GetAsync(attemptId);
				pending.Status.ShouldBe(CommunicationDeliveryStatus.Queued);
				pending.AttemptNumber.ShouldBe(2);
				pending.GetProperty<string>("AnnouncementEmailPayload").ShouldNotBeNull();
				pending.GetProperty<string>("AnnouncementRetryHistory").ShouldNotBeNull().ShouldContain("SMTP_TEMPORARY_REJECTION");
				var unknown = await attempts.GetAsync(unknownAttemptId);
				unknown.Status.ShouldBe(CommunicationDeliveryStatus.UnknownAcceptance);
				unknown.GetProperty<string>("AnnouncementEmailPayload").ShouldBeNull();
				var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
				var key = attemptId.ToString("D");
				var job = await db.Set<BackgroundJobRecord>().SingleAsync(row => row.JobArgs.Contains(key));
				(job.NextTryTime - job.CreationTime).TotalSeconds.ShouldBeGreaterThanOrEqualTo(59);
				retry = JsonSerializer.Deserialize<AnnouncementEmailBatchArgs>(job.JobArgs, JsonOptions)!.Deliveries.Single();
				retry.AttemptNumber.ShouldBe(2);
				var unknownKey = unknownAttemptId.ToString("D");
				(await db.Set<BackgroundJobRecord>().AnyAsync(row => row.JobArgs.Contains(unknownKey))).ShouldBeFalse();

				// Advance just this persisted retry marker without sleeping or contacting SMTP.
				pending.SetProperty("AnnouncementEmailRetryAt", now.AddMinutes(-1).ToString("O"));
				await attempts.UpdateAsync(pending);
				await unit.CompleteAsync();
			}

			await app.DispatchAnnouncementEmailAsync(retry);
			await app.DispatchAnnouncementEmailAsync(retry); // Confirmed acceptance cannot submit again.
			using (var unit = units.Begin(requiresNew: true))
			{
				var stored = await services.GetRequiredService<IRepository<DeliveryAttempt, Guid>>().GetAsync(attemptId);
				stored.Status.ShouldBe(CommunicationDeliveryStatus.Sent);
				stored.AttemptNumber.ShouldBe(2);
				stored.GetProperty<string>("AnnouncementEmailPayload").ShouldBeNull();
				stored.GetProperty<string>("AnnouncementEmailRetryAt").ShouldBeNull();
				await unit.CompleteAsync();
			}
			await gateway.Received(2).SendAsync(Arg.Is<CommunicationSendRequest>(request => request.RecipientSnapshotId == recipientId));
			await gateway.Received(1).SendAsync(Arg.Is<CommunicationSendRequest>(request => request.RecipientSnapshotId == unknownRecipientId));
		}
		finally
		{
			using var unit = units.Begin(requiresNew: true);
			await settings.SetForTenantAsync(tenantId, settingName, previous, forceToSet: true);
			await unit.CompleteAsync();
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Legacy_guardian_delivery_history_displays_and_searches_parent_and_child_separately()
	{
		var id = Guid.NewGuid();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			await services.GetRequiredService<IRepository<CommunicationCampaign, Guid>>().InsertAsync(new CommunicationCampaign(id, tenantId)
			{
				AcademicYearId = Factory.SeededAcademicYearId, CampaignType = "Announcement", Title = "Guardian presentation",
				Status = CommunicationCampaignStatus.PartiallyFailed, PublishedAt = DateTimeOffset.UtcNow.AddHours(-1)
			});
			var parent = new CommunicationRecipientSnapshot(Guid.NewGuid(), tenantId)
			{ CampaignId = id, RecipientType = "ParentGuardian", DisplayName = "Example Parent (Father of Example Child)" };
			await services.GetRequiredService<IRepository<CommunicationRecipientSnapshot, Guid>>().InsertAsync(parent);
			var attempts = services.GetRequiredService<IRepository<DeliveryAttempt, Guid>>();
			foreach (var status in new[] { CommunicationDeliveryStatus.Delivered, CommunicationDeliveryStatus.Failed })
				await attempts.InsertAsync(new DeliveryAttempt(Guid.NewGuid(), tenantId)
				{ CampaignId = id, RecipientSnapshotId = parent.Id, Channel = CommunicationChannelType.Email, Status = status });
			await unit.CompleteAsync();
		}
		foreach (var status in new[] { "Sent", "Failed" })
		foreach (var search in new[] { "Example Parent", "Example Child" })
		{
			var result = await GetAndReadAsync<AnnouncementDeliveryListResult>($"{ScopedUrl($"/{id}/deliveries")}&status={status}&search={Uri.EscapeDataString(search)}");
			result.TotalCount.ShouldBe(1);
			result.Items.Single().RecipientName.ShouldBe("Example Parent");
			result.Items.Single().StudentName.ShouldBe("Example Child");
		}
	}

	[Theory]
	[InlineData("publish")]
	[InlineData("schedule")]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Submitting_A_Title_Only_Draft_Returns_Field_Errors_And_Leaves_It_A_Draft(string action)
	{
		var draft = await PostAndReadAsync<JsonElement>(ScopedUrl(), new
		{
			Title = "Incomplete announcement",
			Channels = Array.Empty<string>(),
			ChannelFormats = Array.Empty<AnnouncementChannelFormatDto>()
		});
		var id = draft.GetProperty("id").GetGuid();
		using var response = await Client.PutAsync(ScopedUrl($"/{id}/{action}"), null);
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var problem = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		var errors = problem.GetProperty("errors");
		errors.TryGetProperty("description", out _).ShouldBeTrue();
		errors.TryGetProperty("startDate", out _).ShouldBeTrue();
		errors.TryGetProperty("endDate", out _).ShouldBeTrue();
		errors.TryGetProperty("notification_preferences", out _).ShouldBeTrue();
		var stored = await GetAndReadAsync<JsonElement>(ScopedUrl($"/{id}"));
		stored.GetProperty("announcementStatus").GetString().ShouldBe("Draft");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Notification_Options_Read_The_Shared_Saved_Channel_Selection()
	{
		const string settingsUrl = "/api/communication/settings/notification-channels";
		const string legacySettingsUrl = "/api/communication/settings/announcement-channels";
		var optionsUrl = $"{settingsUrl}/options?academicYearId={Factory.SeededAcademicYearId}";
		(await GetAndReadAsync<int[]>(settingsUrl)).ShouldBe([(int)CommunicationChannelType.InApp]);
		(await GetAndReadAsync<CommunicationOptionDto[]>(optionsUrl)).Select(option => option.Label)
			.ShouldBe(["In-App"]);

		using var smsUnavailable = await Client.PutAsJsonAsync(settingsUrl, new[] { 0, 2, 1 }, JsonOptions);
		smsUnavailable.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var smsProblem = await smsUnavailable.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		smsProblem.GetProperty("detail").GetString().ShouldContain("SMS delivery is currently unavailable");
		(await GetAndReadAsync<int[]>(settingsUrl)).ShouldBe([(int)CommunicationChannelType.InApp]);

		using var saved = await Client.PutAsJsonAsync(settingsUrl, new[] { 0, 2, 2 }, JsonOptions);
		saved.EnsureSuccessStatusCode();
		(await GetAndReadAsync<int[]>(settingsUrl)).ShouldBe([0, 2]);
		(await GetAndReadAsync<int[]>(legacySettingsUrl)).ShouldBe([0, 2]);
		(await GetAndReadAsync<CommunicationOptionDto[]>(optionsUrl)).Select(option => option.Label)
			.ShouldBe(["WhatsApp", "Email"]);
		(await GetAndReadAsync<CommunicationOptionDto[]>(ScopedUrl("/channel-options")))
			.Select(option => option.Label).ShouldBe(["WhatsApp", "Email"]);

		using var unsupported = await Client.PutAsJsonAsync(settingsUrl, new[] { 4 }, JsonOptions);
		unsupported.IsSuccessStatusCode.ShouldBeFalse();
		(await GetAndReadAsync<int[]>(settingsUrl)).ShouldBe([0, 2]);

		using var cleared = await Client.PutAsJsonAsync(settingsUrl, Array.Empty<int>(), JsonOptions);
		cleared.EnsureSuccessStatusCode();
		(await GetAndReadAsync<int[]>(settingsUrl)).ShouldBeEmpty();
		(await GetAndReadAsync<CommunicationOptionDto[]>(optionsUrl)).ShouldBeEmpty();
	}

	[Theory]
	[InlineData("publish")]
	[InlineData("schedule")]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Legacy_Sms_Announcement_Remains_A_Draft_And_Returns_An_Actionable_Error(string action)
	{
		var draft = await PostAndReadAsync<JsonElement>(ScopedUrl(), new
		{
			Title = "SMS announcement draft",
			Channels = new[] { "Sms", "InApp" }
		});
		var id = draft.GetProperty("id").GetGuid();
		using var response = await Client.PutAsync(ScopedUrl($"/{id}/{action}"), null);
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var problem = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		problem.GetProperty("detail").GetString().ShouldContain("SMS delivery is currently unavailable");
		var stored = await GetAndReadAsync<JsonElement>(ScopedUrl($"/{id}"));
		stored.GetProperty("announcementStatus").GetString().ShouldBe("Draft");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Save_Draft_Preserves_Publish_And_Due_Time_Without_Sending()
	{
		var publishAt = await StartOfAcademicYearAsync();
		var dueAt = publishAt.AddDays(1);

		var created = await PostAndReadAsync<JsonElement>(ScopedUrl(), new
		{
			Title = "Draft announcement",
			StartDate = publishAt.ToOffset(TimeSpan.FromHours(5.5)),
			EndDate = dueAt.ToOffset(TimeSpan.FromHours(5.5)),
			RequiresAcknowledgement = true
		});

		var stored = await GetAndReadAsync<JsonElement>(ScopedUrl($"/{created.GetProperty("id").GetGuid()}"));
		stored.GetProperty("scheduledAt").GetDateTimeOffset().ShouldBe(publishAt);
		stored.GetProperty("dueAt").GetDateTimeOffset().ShouldBe(dueAt);
		stored.GetProperty("requiresAcknowledgement").GetBoolean().ShouldBeTrue();
		stored.GetProperty("announcementStatus").GetString().ShouldBe("Draft");
		(stored.TryGetProperty("publishedAt", out var publishedAt) ? publishedAt.ValueKind : JsonValueKind.Null)
			.ShouldBe(JsonValueKind.Null);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Auto_Group_Draft_Persists_The_Mode_And_Selected_Roles()
	{
		var staffRoleId = Guid.NewGuid();
		var created = await PostAndReadAsync<JsonElement>(ScopedUrl(), new
		{
			Title = "Auto group draft",
			AudienceMode = "AutoGroup",
			AutoGroup = new
			{
				Roles = new[] { "Parents", "Students", "Staff" }, StaffType = "All",
				StaffRoleIds = new[] { staffRoleId }
			},
			Channels = Array.Empty<string>()
		});

		var stored = await GetAndReadAsync<JsonElement>(ScopedUrl($"/{created.GetProperty("id").GetGuid()}"));
		var audience = stored.GetProperty("audienceDefinition");
		audience.GetProperty("announcementAudienceMode").GetString().ShouldBe("AutoGroup");
		audience.GetProperty("autoGroup").GetProperty("roles").GetArrayLength().ShouldBe(3);
		audience.GetProperty("autoGroup").GetProperty("staffRoleIds").GetArrayLength().ShouldBe(1);
		audience.GetProperty("autoGroup").GetProperty("staffRoleIds")[0].GetGuid().ShouldBe(staffRoleId);
		stored.GetProperty("channels").GetArrayLength().ShouldBe(0);
	}

	[Theory]
	[InlineData("board", "Select one board")]
	[InlineData("medium", "Select one medium")]
	[InlineData("organization", "Select one organization")]
	[InlineData("class", "Select one class")]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Auto_Group_Rejects_A_Child_Filter_When_Its_Parent_Has_Multiple_Selections(
		string parent, string issue)
	{
		var autoGroup = new
		{
			Roles = new[] { "Students" },
			BoardIds = FilterIds(parent == "board"),
			MediumIds = FilterIds(parent == "medium"),
			OrganizationIds = FilterIds(parent == "organization"),
			ClassIds = FilterIds(parent == "class"),
			DivisionIds = FilterIds(false)
		};

		var preview = await PostAndReadAsync<JsonElement>(ScopedUrl("/audience/preview"), new
		{
			AudienceMode = "AutoGroup",
			AutoGroup = autoGroup,
			Channels = new[] { CommunicationChannelType.InApp }
		});

		preview.GetProperty("totalRecipients").GetInt32().ShouldBe(0);
		preview.GetProperty("canSchedule").GetBoolean().ShouldBeFalse();
		(preview.GetProperty("issues")[0].GetString() ?? string.Empty).ShouldContain(issue);

		using var draft = await Client.PostAsJsonAsync(ScopedUrl(), new
		{
			Title = "Invalid auto group",
			AudienceMode = "AutoGroup",
			AutoGroup = autoGroup
		}, JsonOptions);
		draft.IsSuccessStatusCode.ShouldBeFalse();
	}

	private static Guid[] FilterIds(bool multiple) => multiple ? [Guid.NewGuid(), Guid.NewGuid()] : [Guid.NewGuid()];

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Rejects_Due_Time_At_Or_Before_Publish_Time()
	{
		var publishAt = await StartOfAcademicYearAsync();
		using var response = await Client.PostAsJsonAsync(ScopedUrl(), new
		{
			Title = "Invalid schedule",
			StartDate = publishAt,
			EndDate = publishAt
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var error = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		(error.GetProperty("errors").GetProperty("endDate")[0].GetString() ?? string.Empty)
			.ShouldContain("after publish date and time");
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Rejects_Either_Date_Outside_The_Stored_Academic_Year(bool publish)
	{
		var first = await StartOfAcademicYearAsync();
		var outside = first.AddMinutes(-1);
		using var response = await Client.PostAsJsonAsync(ScopedUrl(), new
		{
			Title = "Outside the year",
			StartDate = publish ? outside : (DateTimeOffset?)null,
			EndDate = publish ? null : (DateTimeOffset?)outside
		}, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var error = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		(error.GetProperty("errors").GetProperty(publish ? "startDate" : "endDate")[0].GetString() ?? string.Empty)
			.ShouldContain("within the academic year");
	}

	private async Task<DateTimeOffset> StartOfAcademicYearAsync()
	{
		var year = await GetAndReadAsync<JsonElement>($"/api/app/academic-year/{Factory.SeededAcademicYearId}");
		var firstDay = DateOnly.ParseExact(year.GetProperty("startDate").GetString()![..10], "yyyy-MM-dd");
		return new DateTimeOffset(firstDay.ToDateTime(TimeOnly.MinValue), TimeSpan.FromMinutes(330));
	}

	[Theory]
	[InlineData(CommunicationChannelType.InApp, null, "Classes resume on Monday", "Classes resume on Monday", false)]
	[InlineData(CommunicationChannelType.InApp, "Hello {{recipient_name}}\n{{message}}", "Bring your sports kit", "Hello Aarav Shah", false)]
	[InlineData(CommunicationChannelType.InApp, "{{student_class}} / {{student_division}} / {{student_roll_number}} / {{student_gr_number}} / {{student_house}}\n{{message}}", "Sports day", "Class 8 / A / 12 / GR-1042 / Green", false)]
	[InlineData(CommunicationChannelType.Email, "{{message}}\n{{employee_code}} {{employee_department}} {{employee_role}}", "Staff meeting", "Staff meeting", false)]
	[InlineData(CommunicationChannelType.Email, "{{title}}\n{{message}}", "Visit the school office", "Open house", false)]
	[InlineData(CommunicationChannelType.Email, "By {{due_at}}\n{{message}}", "Return the consent form", "17/12/2026 16:30", false)]
	[InlineData(CommunicationChannelType.Email, "{{message}}\n{{action_link}}", "Review the timetable", "https://example.test/school", false)]
	[InlineData(CommunicationChannelType.Email, "{{message}}\n{{document_link}}", "Read the circular", "See attached documents.", false)]
	[InlineData(CommunicationChannelType.Email, "{{unknown}}\n{{message}}", "Science fair submissions", "Unknown field", true)]
	[InlineData(CommunicationChannelType.InApp, "{{due_at\n{{message}}", "Library reminder", "A field is incomplete", true)]
	[InlineData(CommunicationChannelType.Sms, "{{message}}", "Parent meeting at 10 AM", "Parent meeting at 10 AM", false)]
	[InlineData(CommunicationChannelType.Sms, "{{message}}{{message}}{{message}}", "REPEAT_LONG", "aaaa", false)]
	[InlineData(CommunicationChannelType.WhatsApp, null, "Basketball trials on Friday", "Basketball trials on Friday", false)]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Preview_Renders_Announcement_Examples(CommunicationChannelType channel,
		string? format, string message, string expected, bool hasError)
	{
		var results = await PostAndReadAsync<JsonElement>(ScopedUrl("/formats/preview"), new
		{
			Title = "Open house",
			Message = message == "REPEAT_LONG" ? new string('a', 310) : $"<p>{message}</p>",
			LinkUrl = "https://example.test/school",
			HasDocuments = true,
			EndDate = new DateTimeOffset(2026, 12, 17, 16, 30, 0, TimeSpan.FromMinutes(330)),
			Channels = new[] { channel },
			ChannelFormats = format == null ? Array.Empty<AnnouncementChannelFormatDto>() :
				new[] { new AnnouncementChannelFormatDto { Channel = channel, Body = format } }
		});

		var result = results[0];
		var errors = result.GetProperty("errors");
		if (hasError)
			errors.GetRawText().ShouldContain(expected);
		else
		{
			errors.GetArrayLength().ShouldBe(0);
			(result.GetProperty("body").GetString() ?? string.Empty).ShouldContain(expected);
		}
		if (message == "REPEAT_LONG") result.GetProperty("smsSegments").GetInt32().ShouldBe(7);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Draft_Retains_Its_Formats_In_The_Announcement_Response()
	{
		const string inAppBody = "{{message}}\n{{action_link}}{{document_link}}";
		const string emailBody = "{{message}}\n{{document_link}}";
		var created = await PostAndReadAsync<JsonElement>(ScopedUrl(), new
		{
			Title = "Customized draft",
			Message = "<p>Read the announcement.</p>",
			Channels = new[] { "In-App", "Email" },
			ChannelFormats = new[]
			{
				new { Channel = CommunicationChannelType.InApp, Body = inAppBody },
				new { Channel = CommunicationChannelType.Email, Body = emailBody }
			}
		});
		var stored = await GetAndReadAsync<JsonElement>(ScopedUrl($"/{created.GetProperty("id").GetGuid()}"));
		stored.GetProperty("channelFormats")[0].GetProperty("body").GetString().ShouldBe(inAppBody);
		stored.GetProperty("channelFormats")[1].GetProperty("body").GetString().ShouldBe(emailBody);
		stored.GetProperty("announcementStatus").GetString().ShouldBe("Draft");
	}
}
