using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Settings;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Communication;

internal sealed class SchoolScheduleDirectDelivery
{
	public Guid Id { get; init; } = Guid.NewGuid();
	public SchoolScheduleInvitee Person { get; init; } = null!;
	public CommunicationChannelType Channel { get; init; }
	public string Status { get; set; } = "Sending";
	public string? FailureReason { get; set; }
	public DateTimeOffset? SentAt { get; set; }
	public DateTimeOffset? LastAttemptAt { get; set; }
	public DateTimeOffset? ClaimedAt { get; set; }
	public int AttemptNumber { get; set; } = 1;
	public bool AcceptanceUnknown { get; set; }
	public List<SchoolScheduleDirectDeliveryHistory> History { get; init; } = [];

	internal static List<SchoolScheduleDirectDelivery> Create(SchoolScheduleNotice notice, IReadOnlyCollection<SchoolScheduleInvitee> people)
	{
		var result = new List<SchoolScheduleDirectDelivery>();
		if (notice.DirectInbox)
			result.AddRange(people.DistinctBy(person => person.UserId ?? person.Id).Select(person => new SchoolScheduleDirectDelivery
				{ Person = person, Channel = CommunicationChannelType.InApp }));
		if (notice.DirectEmail)
			result.AddRange(people.DistinctBy(person => person.Email is { Length: > 0 } ? person.Email.Trim().ToUpperInvariant() : person.Id.ToString("N"))
				.Select(person => new SchoolScheduleDirectDelivery { Person = person, Channel = CommunicationChannelType.Email }));
		return result;
	}

	internal bool CanRetry => Status == "Failed" && !AcceptanceUnknown && !ClaimedAt.HasValue;

	internal void Complete(string status, string? reason, DateTimeOffset? sentAt = null, bool unknown = false)
	{
		Status = status;
		FailureReason = reason;
		SentAt = sentAt;
		LastAttemptAt = DateTimeOffset.UtcNow;
		AcceptanceUnknown = unknown;
		ClaimedAt = null;
	}

	internal void Retry(Guid actorId, DateTimeOffset now)
	{
		History.Add(new(AttemptNumber, FailureReason, actorId, now));
		AttemptNumber++;
		Complete("Sending", null);
	}
}

internal sealed record SchoolScheduleDirectDeliveryHistory(int AttemptNumber, string? FailureReason, Guid RetriedBy, DateTimeOffset RetriedAt);

public sealed record SchoolScheduleDirectDeliveryArgs(Guid TenantId, Guid ScheduleId, string Revision, Guid DeliveryId, int AttemptNumber);

public sealed class SchoolScheduleDirectDeliveryJob(IRepository<SchoolSchedule, Guid> entries, ICurrentTenant tenant,
	IUnitOfWorkManager units, ICommunicationSettingsLock writeLock, SchoolScheduleInboxDelivery inbox,
	SchoolScheduleEmailDelivery email) : AsyncBackgroundJob<SchoolScheduleDirectDeliveryArgs>, ITransientDependency
{
	public override async Task ExecuteAsync(SchoolScheduleDirectDeliveryArgs args)
	{
		using var school = tenant.Change(args.TenantId);
		SchoolScheduleNotice? notice;
		SchoolScheduleDirectDelivery? delivery;
		using (var unit = units.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true))
		{
			await LockAsync(args);
			var entry = await entries.FindAsync(args.ScheduleId);
			if (entry is not { Scheduled: true } || entry.TenantId != args.TenantId) return;
			var state = SchoolScheduleState.Read(entry);
			(notice, delivery) = Find(state, args);
			if (notice is null || delivery is null || delivery.Status != "Sending") return;
			if (delivery.ClaimedAt.HasValue)
			{
				// A previous worker might have reached the provider. Never send the same claim twice.
				if (delivery.ClaimedAt > DateTimeOffset.UtcNow.AddMinutes(-5)) return;
				delivery.Complete("Failed", "Email acceptance could not be confirmed.", unknown: true);
			}
			else if (!notice.IsCurrent(DateTimeOffset.UtcNow) || notice.Action == "Reminder" && state.Occurrence(notice.Key!)?.Start != notice.Start)
				delivery.Complete("Failed", "Notification expired or was superseded.");
			else if (delivery.Channel == CommunicationChannelType.InApp)
				await inbox.DeliverAsync(entry, state, notice with { People = [delivery.Person], DirectDeliveries = [delivery] }, args.Revision);
			else if (!await email.CanSendAsync(delivery.Person))
				delivery.Complete("Failed", "No eligible email address or provider is unavailable.");
			else delivery.ClaimedAt = DateTimeOffset.UtcNow;
			state.SaveDeliveryDetails(entry);
			await entries.UpdateAsync(entry);
			await unit.CompleteAsync();
			if (!delivery.ClaimedAt.HasValue) return;
		}

		// The claim is durable before external I/O. A failure to persist the response remains ambiguous.
		var result = await email.SendAsync(args.ScheduleId, notice!, delivery!);
		using var outcome = units.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
		await LockAsync(args);
		var current = await entries.FindAsync(args.ScheduleId);
		if (current is null || current.TenantId != args.TenantId) return;
		var latest = SchoolScheduleState.Read(current);
		var (_, attempt) = Find(latest, args);
		if (attempt is null || !attempt.ClaimedAt.HasValue) return;
		attempt.Complete(result.Status == CommunicationDeliveryStatus.Sent ? "Sent" : "Failed", result.ErrorMessage,
			result.SentAt, result.ErrorCode == "SMTP_SEND_UNCONFIRMED");
		latest.SaveDeliveryDetails(current);
		await entries.UpdateAsync(current);
		await outcome.CompleteAsync();
	}

	private Task LockAsync(SchoolScheduleDirectDeliveryArgs args) => writeLock.AcquireAsync(args.TenantId, $"schedule-notice:{args.ScheduleId:N}");

	private static (SchoolScheduleNotice?, SchoolScheduleDirectDelivery?) Find(SchoolScheduleState state, SchoolScheduleDirectDeliveryArgs args)
	{
		var notice = state.Notices.GetValueOrDefault(args.Revision);
		return (notice, notice?.DirectDeliveries?.FirstOrDefault(row => row.Id == args.DeliveryId && row.AttemptNumber == args.AttemptNumber));
	}
}
