using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Communication.Settings;
using ShikshaMitra.Students;
using Volo.Abp.Authorization;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Communication;

public partial class SchoolScheduleAppService
{
	private sealed record DeliveryEvidence(List<NotificationIntent> Intents, List<NotificationDispatch> Dispatches,
		List<CommunicationRecipientSnapshot> Recipients, List<DeliveryAttempt> Attempts, List<NotificationInboxItem> Inbox);
	private sealed record ScheduleDeliveryEvidence(SchoolScheduleDeliveryRow Row, string Revision,
		SchoolScheduleDirectDelivery? Direct = null, NotificationDispatch? Dispatch = null, NotificationIntent? Intent = null,
		Guid? StudentId = null);

	private IRepository<T, Guid> DeliveryRepository<T>() where T : class, Volo.Abp.Domain.Entities.IEntity<Guid> =>
		LazyServiceProvider.LazyGetRequiredService<IRepository<T, Guid>>();

	private async Task<DeliveryEvidence> LoadDeliveryEvidenceAsync(Guid[] scheduleIds)
	{
		if (scheduleIds.Length == 0) return new([], [], [], [], []);
		var intents = await AsyncExecuter.ToListAsync((await DeliveryRepository<NotificationIntent>().GetQueryableAsync())
			.Where(row => row.TenantId == CurrentTenant.Id && row.SourceType == SchoolScheduleNotificationSource.Source &&
				row.EventKey == SchoolScheduleNotificationSource.Event && scheduleIds.Contains(row.SourceId)));
		var intentIds = intents.Select(row => row.Id).ToArray();
		var dispatches = intentIds.Length == 0 ? [] : await AsyncExecuter.ToListAsync((await DeliveryRepository<NotificationDispatch>().GetQueryableAsync())
			.Where(row => row.TenantId == CurrentTenant.Id && intentIds.Contains(row.IntentId)));
		var recipientIds = dispatches.Where(row => row.RecipientSnapshotId.HasValue).Select(row => row.RecipientSnapshotId!.Value).Distinct().ToArray();
		var attemptIds = dispatches.Where(row => row.DeliveryAttemptId.HasValue).Select(row => row.DeliveryAttemptId!.Value).Distinct().ToArray();
		var recipients = recipientIds.Length == 0 ? [] : await AsyncExecuter.ToListAsync((await DeliveryRepository<CommunicationRecipientSnapshot>().GetQueryableAsync())
			.Where(row => row.TenantId == CurrentTenant.Id && recipientIds.Contains(row.Id)));
		var attempts = attemptIds.Length == 0 ? [] : await AsyncExecuter.ToListAsync((await DeliveryRepository<DeliveryAttempt>().GetQueryableAsync())
			.Where(row => row.TenantId == CurrentTenant.Id && attemptIds.Contains(row.Id)));
		var inbox = await AsyncExecuter.ToListAsync((await DeliveryRepository<NotificationInboxItem>().GetQueryableAsync())
			.Where(row => row.TenantId == CurrentTenant.Id && row.SourceType == SchoolScheduleNotificationSource.Source &&
				scheduleIds.Contains(row.SourceId) && row.DispatchId == null));
		return new(intents, dispatches, recipients, attempts, inbox);
	}

	private static string? DeliveryOccurrence(SchoolScheduleState state, string? key, bool cancelled)
	{
		if (!cancelled || key is not null && state.Notices.Values.Any(notice => MatchesOccurrence(notice, key, true))) return key;
		return state.Notices.Values.Where(notice => notice.Action == "Cancelled").OrderByDescending(notice => notice.Due)
			.Select(notice => notice.Key ?? notice.OccurrenceKeys?.FirstOrDefault() ?? SchoolScheduleRecurrence.Key(notice.Start.DateTime)).FirstOrDefault() ?? key;
	}

	private static bool MatchesOccurrence(SchoolScheduleNotice notice, string? key, bool cancelled) =>
		(cancelled ? notice.Action == "Cancelled" : notice.Action != "Cancelled") &&
		(key is null || notice.OccurrenceKeys?.Contains(key) == true || notice.OccurrenceKeys is null && (notice.Key is null || notice.Key == key));

	private static string AudienceType(SchoolScheduleInvitee person) => person.PortalAccountType switch
	{
		"student" => "Student", "guardian" => "ParentGuardian", _ => "Employee"
	};

	private static Guid EvidenceId(string revision, Guid recipient, CommunicationChannelType channel) =>
		new(SHA256.HashData(Encoding.UTF8.GetBytes($"{revision}:{recipient:N}:{channel}"))[..16]);

	private static List<ScheduleDeliveryEvidence> DeliveryRows(SchoolSchedule entry, SchoolScheduleState state, string? occurrenceKey,
		bool cancelled, DeliveryEvidence evidence, DateTimeOffset now, bool allOccurrences = false)
	{
		var rows = new List<ScheduleDeliveryEvidence>();
		var snapshots = evidence.Recipients.ToDictionary(row => row.Id);
		var attempts = evidence.Attempts.ToDictionary(row => row.Id);
		foreach (var (revision, notice) in state.Notices)
		{
			if (notice.Due > now || !allOccurrences && !MatchesOccurrence(notice, occurrenceKey, cancelled)) continue;
			var active = notice.IsCurrent(now) && !(notice.Action == "Reminder" && state.Occurrence(notice.Key!)?.Start != notice.Start);
			var people = notice.People ?? state.AudienceFor(notice.Key);
			if (notice.DirectDeliveries is not null)
			{
				foreach (var delivery in notice.DirectDeliveries)
				{
					var staleClaim = delivery.ClaimedAt <= now.AddMinutes(-5);
					var expired = !active && delivery.Status == "Sending";
					var status = staleClaim || expired ? "Failed" : delivery.Status;
					var reason = staleClaim ? "Email acceptance could not be confirmed." : expired ? "Notification expired or was superseded." : delivery.FailureReason;
					var presentation = RecipientPresentation.For(delivery.Person);
					rows.Add(new(new(delivery.Id, presentation.Name, AudienceType(delivery.Person), delivery.Channel, notice.Action,
						status, delivery.SentAt, reason, active && !notice.SupersededInPart && delivery.CanRetry)
						{ LastAttemptAt = delivery.ClaimedAt ?? delivery.LastAttemptAt ?? notice.Due,
							StudentName = presentation.StudentName,
							GrNumber = delivery.Person.Personalization?.GetValueOrDefault("student_gr_number"),
							ClassName = delivery.Person.Personalization?.GetValueOrDefault("student_class"),
							DivisionName = delivery.Person.Personalization?.GetValueOrDefault("student_division") }, revision, delivery, StudentId: delivery.Person.PortalStudentId));
				}
			}
			else
			{
				// Legacy In-App has durable recipient evidence; a queued legacy email has no confirmed outcome.
				foreach (var delivery in SchoolScheduleDirectDelivery.Create(notice, people))
				{
					var inbox = evidence.Inbox.FirstOrDefault(row => row.SourceId == entry.Id && row.UserId == delivery.Person.UserId && row.LogicalKey == $"school-schedule:{revision}");
					var sent = delivery.Channel == CommunicationChannelType.InApp && inbox is not null;
					var reason = delivery.Channel == CommunicationChannelType.Email && notice.EmailQueued
						? "Legacy email was queued; acceptance is unavailable." : "No confirmed delivery outcome is available.";
					var presentation = RecipientPresentation.For(delivery.Person);
					rows.Add(new(new(EvidenceId(revision, delivery.Person.Id, delivery.Channel), presentation.Name, AudienceType(delivery.Person),
						delivery.Channel, notice.Action, sent ? "Sent" : "Failed", sent ? new DateTimeOffset(DateTime.SpecifyKind(inbox!.CreationTime, DateTimeKind.Utc)) : null,
						sent ? null : reason, false) { LastAttemptAt = notice.Due, StudentName = presentation.StudentName,
						GrNumber = delivery.Person.Personalization?.GetValueOrDefault("student_gr_number"),
						ClassName = delivery.Person.Personalization?.GetValueOrDefault("student_class"),
						DivisionName = delivery.Person.Personalization?.GetValueOrDefault("student_division") }, revision, StudentId: delivery.Person.PortalStudentId));
				}
			}
			var intents = evidence.Intents.Where(row => row.SourceId == entry.Id && row.SourceRevision == revision).ToDictionary(row => row.Id);
			var dispatches = evidence.Dispatches.Where(row => intents.ContainsKey(row.IntentId)).ToList();
			foreach (var dispatch in dispatches)
			{
				var intent = intents[dispatch.IntentId];
				var recipient = snapshots.GetValueOrDefault(dispatch.RecipientSnapshotId ?? Guid.Empty);
				var attempt = attempts.GetValueOrDefault(dispatch.DeliveryAttemptId ?? Guid.Empty);
				var status = dispatch.Status switch
				{
					NotificationDispatchState.ProviderAccepted or NotificationDispatchState.Delivered or NotificationDispatchState.Read => "Sent",
						NotificationDispatchState.Pending or NotificationDispatchState.Processing when active => "Sending",
						_ => "Failed"
				};
				var retry = active && !notice.SupersededInPart && attempt is not null && dispatch.ExpiresAt > now &&
					NotificationDispatchRetryPolicy.AllowsStaffRetry(intent.Status, intent.PlanningCompletedAt) &&
					NotificationDispatchRetryPolicy.CanRequestStaffRetry(dispatch, attempt);
				var presentation = recipient == null ? new RecipientPresentation("Unavailable recipient") : RecipientPresentation.For(recipient);
				rows.Add(new(new(dispatch.Id, presentation.Name, recipient?.RecipientType ?? "Unknown",
					dispatch.Channel, notice.Action, status, dispatch.AcceptedAt, status == "Failed" ? dispatch.ErrorCode ?? "Delivery failed" : null,
					retry) { LastAttemptAt = dispatch.IoStartedAt ?? attempt?.QueuedAt ?? intent.DueAt, StudentName = presentation.StudentName }, revision, Dispatch: dispatch, Intent: intent,
					StudentId: recipient?.RecipientType is "Student" or "ParentGuardian" ? recipient.RecipientId : null));
			}
			// Show intended rule-channel deliveries during planning, including recipients for whom no dispatch can be created.
			var planning = (!notice.RulesQueued && notice.DirectDeliveries is not null && intents.Count == 0) ||
				intents.Values.Any(intent => intent.Status is NotificationIntentState.Ready or NotificationIntentState.Scheduled or NotificationIntentState.Processing);
			foreach (var channel in notice.RuleChannels)
			foreach (var person in people.DistinctBy(person => person.UserId ?? person.Id))
			{
				if (dispatches.Any(dispatch => dispatch.Channel == channel && snapshots.TryGetValue(dispatch.RecipientSnapshotId ?? Guid.Empty, out var recipient) &&
					(recipient.UserId.HasValue && recipient.UserId == person.UserId || recipient.RecipientId == person.Id ||
						person.EmailRecipientId.HasValue && recipient.RecipientId == person.EmailRecipientId))) continue;
				var pending = active && planning && person.UserId.HasValue;
				var presentation = RecipientPresentation.For(person);
				rows.Add(new(new(EvidenceId(revision, person.Id, channel), presentation.Name, AudienceType(person), channel, notice.Action,
					pending ? "Sending" : "Failed", null, pending ? null : "No eligible notification route or dispatch is available.", false)
					{ LastAttemptAt = notice.Due, StudentName = presentation.StudentName,
					GrNumber = person.Personalization?.GetValueOrDefault("student_gr_number"),
					ClassName = person.Personalization?.GetValueOrDefault("student_class"),
					DivisionName = person.Personalization?.GetValueOrDefault("student_division") }, revision, StudentId: person.PortalStudentId));
			}
		}
		return rows;
	}

	private async Task<SchoolSchedule> RequireDeliveryAccessAsync(Guid id, Guid yearId)
	{
		var entry = await GetEntryAsync(id);
		if (entry.AcademicYearId != yearId || !entry.Scheduled || !IsOrganizer(entry, UserId) || !await CanManageAsync(yearId))
			throw new AbpAuthorizationException();
		return entry;
	}

	private static bool DeliveryCancelled(SchoolScheduleState state, string? key) => state.Cancelled || state.AllOccurrencesCancelled() ||
		(key is not null && state.CalendarOccurrence(key)?.Cancelled == true);

	private string? ResolveDeliveryOccurrence(SchoolScheduleState state, string? key, bool cancelled)
	{
		if (key is null && !cancelled)
		{
			var dates = state.Dates(Now.UtcDateTime.AddYears(10)).ToList();
			key = (dates.FirstOrDefault(date => date.End > Now) ?? dates.LastOrDefault())?.Key;
		}
		return DeliveryOccurrence(state, key, cancelled);
	}

	public async Task<SchoolScheduleDeliveryList> GetDeliveriesAsync(Guid id, Guid academicYearId, string? occurrenceKey, string status,
		string? search = null, int skipCount = 0, int maxResultCount = 10)
	{
		if (status is not ("Sending" or "Sent" or "Failed") || search?.Length > 120)
			throw SchoolScheduleRecurrence.Invalid("Choose a valid delivery status or shorten the search.");
		var entry = await RequireDeliveryAccessAsync(id, academicYearId);
		var state = SchoolScheduleState.Read(entry);
		var cancelled = DeliveryCancelled(state, occurrenceKey);
		var evidence = await LoadDeliveryEvidenceAsync([id]);
		var rows = DeliveryRows(entry, state, ResolveDeliveryOccurrence(state, occurrenceKey, cancelled), cancelled, evidence, Now)
			.Where(item => item.Row.Status == status).ToList();
		var retryable = rows.Count(item => item.Row.CanRetry);
		if (!string.IsNullOrWhiteSpace(search))
			rows = rows.Where(item => item.Row.RecipientName.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) ||
				item.Row.StudentName?.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) == true ||
				item.Row.RecipientType.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) || item.Row.NotificationType.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
		var page = rows.OrderBy(item => item.Row.RecipientName).ThenBy(item => item.Row.Channel).ThenBy(item => item.Row.Id)
			.Skip(Math.Max(0, skipCount)).Take(Math.Clamp(maxResultCount, 1, 100)).ToList();
		var missing = page.Where(item => item.StudentId.HasValue && (string.IsNullOrEmpty(item.Row.GrNumber) ||
			string.IsNullOrEmpty(item.Row.ClassName) || string.IsNullOrEmpty(item.Row.DivisionName)))
			.Select(item => item.StudentId!.Value).Distinct().ToArray();
		if (missing.Length == 0) return new(rows.Count, page.Select(item => item.Row).ToList(), retryable);
		var repository = LazyServiceProvider.LazyGetRequiredService<IStudentRepository>();
		var students = CommunicationAcademicAudience.InYear(await repository.GetQueryableWithoutAutoIncludesAsync(), academicYearId,
			await scopes.GetUserScopeAsync(UserId));
		var placements = await AsyncExecuter.ToListAsync(students.Where(student => missing.Contains(student.Id))
			.Select(student => new { student.Id, student.GrNumber, student.GrNo,
				ClassName = student.Standard == null ? null : student.Standard.Name,
				DivisionName = student.Division == null ? null : student.Division.Name }));
		var byStudent = placements.ToDictionary(student => student.Id);
		return new(rows.Count, page.Select(item => byStudent.GetValueOrDefault(item.StudentId ?? Guid.Empty) is { } student
			? item.Row with { GrNumber = item.Row.GrNumber ?? student.GrNumber ?? student.GrNo?.ToString(System.Globalization.CultureInfo.InvariantCulture),
				ClassName = item.Row.ClassName ?? student.ClassName, DivisionName = item.Row.DivisionName ?? student.DivisionName }
			: item.Row).ToList(), retryable);
	}

	public async Task<int> RetryDeliveriesAsync(Guid id, SchoolScheduleDeliveryRetry input)
	{
		if (CurrentTenant.Id is not Guid tenantId) throw new AbpAuthorizationException();
		await LazyServiceProvider.LazyGetRequiredService<ICommunicationSettingsLock>().AcquireAsync(tenantId, $"schedule-notice:{id:N}");
		var entry = await RequireDeliveryAccessAsync(id, input.AcademicYearId);
		var state = SchoolScheduleState.Read(entry);
		var cancelled = DeliveryCancelled(state, input.OccurrenceKey);
		var evidence = await LoadDeliveryEvidenceAsync([id]);
		var now = Now;
		var selected = DeliveryRows(entry, state, ResolveDeliveryOccurrence(state, input.OccurrenceKey, cancelled), cancelled, evidence, now)
			.Where(item => item.Row.CanRetry && (!input.AttemptId.HasValue || item.Row.Id == input.AttemptId)).ToList();
		var jobs = LazyServiceProvider.LazyGetRequiredService<IBackgroundJobManager>();
		var count = 0;
		foreach (var item in selected.Where(item => item.Direct is not null))
		{
			item.Direct!.Retry(UserId, now);
			await jobs.EnqueueAsync(new SchoolScheduleDirectDeliveryArgs(tenantId, id, item.Revision, item.Direct.Id, item.Direct.AttemptNumber));
			count++;
		}
		if (count > 0)
		{
			state.SaveDeliveryDetails(entry);
			await DeliveryRepository<SchoolSchedule>().UpdateAsync(entry);
		}
		var outcomeLock = LazyServiceProvider.LazyGetRequiredService<NotificationOutcomeLock>();
		var readiness = LazyServiceProvider.LazyGetRequiredService<NotificationDispatchReadiness>();
		var outcomes = LazyServiceProvider.LazyGetRequiredService<NotificationOutcomeProjector>();
		var dispatchRepository = DeliveryRepository<NotificationDispatch>();
		var intentRepository = DeliveryRepository<NotificationIntent>();
		var operations = new HashSet<Guid>();
		foreach (var item in selected.Where(item => item.Dispatch?.CampaignId is not null).OrderBy(item => item.Dispatch!.CampaignId))
		{
			var operationId = item.Dispatch!.CampaignId!.Value;
			await outcomeLock.AcquireStaffActionAsync(operationId, CancellationToken.None);
			var operation = await DeliveryRepository<CommunicationCampaign>().GetAsync(operationId);
			if (!NotificationDispatchRetryPolicy.AllowsStaffRetry(operation.Status)) continue;
			var dispatch = await dispatchRepository.GetAsync(item.Row.Id);
			var last = dispatch.DeliveryAttemptId is Guid attemptId ? await DeliveryRepository<DeliveryAttempt>().FindAsync(attemptId) : null;
			if (last is null || !NotificationDispatchRetryPolicy.CanRequestStaffRetry(dispatch, last)) continue;
			var intent = await intentRepository.GetAsync(dispatch.IntentId);
			if (!NotificationDispatchRetryPolicy.AllowsStaffRetry(intent.Status, intent.PlanningCompletedAt)) continue;
			var proposed = dispatch.NextAttemptAt > now ? dispatch.NextAttemptAt : now;
			var decision = await readiness.CheckAsync(intent, dispatch, proposed, CancellationToken.None);
			if (decision.ExclusionCode != null || !decision.DueAt.HasValue || dispatch.ExpiresAt <= decision.DueAt) continue;
			dispatch.RetryDefiniteRejection(now, decision.DueAt.Value);
			await dispatchRepository.UpdateAsync(dispatch);
			await NotificationOutcomeProjector.ReopenIntentAsync(intentRepository, AsyncExecuter, tenantId, dispatch, CancellationToken.None);
			operations.Add(operationId);
			count++;
		}
		if (operations.Count > 0)
		{
			await CurrentUnitOfWork!.SaveChangesAsync();
			foreach (var operation in operations) await outcomes.RefreshLockedAsync(tenantId, operation, CancellationToken.None);
		}
		return count;
	}
}
