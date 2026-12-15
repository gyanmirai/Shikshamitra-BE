using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Notifications;

[RemoteService(false), DisableAuditing]
public class StudentNotificationHistoryAppService(StudentNotificationStaffAccess access, StudentNotificationHistorySources sources,
	StudentNotificationCatalogue catalogue, AcademicNotificationHistoryRows history, IRepository<CommunicationCampaign, Guid> campaigns,
	IRepository<NotificationIntent, Guid> intents, IDataProtectionProvider protection, StudentLifecycleNotificationRecords lifecycleRecords,
	StudentLifecycleNotificationAudience lifecycleAudience, AdmissionApplicationScopeAccessService admissions, IPermissionChecker permissions)
	: ApplicationService, IStudentNotificationHistoryAppService
{
	private sealed record Cursor(DateTime CreatedAt, Guid OperationId);
	private sealed class Candidate
	{
		public Guid Id { get; init; }
		public required string EventKey { get; init; }
		public required string SourceType { get; init; }
		public Guid SourceId { get; init; }
		public string? DatedSourceRevision { get; init; }
		public CommunicationCampaignStatus Status { get; init; }
		public DateTime CreatedAt { get; init; }
		public DateTimeOffset? PublishedAt { get; init; }
		public DateTimeOffset? ScheduledAt { get; init; }
	}

	public virtual async Task<AcademicNotificationRecentDeliveriesDto> GetRecentAsync(string? eventKey, string? cursor,
		CancellationToken cancellationToken = default)
	{
		const int pageSize = 15;
		const int scanSize = 40;
		var (tenantId, actorId, scope) = await access.RequireAsync(StudentNotificationStaffAccess.View, cancellationToken);
		if (eventKey?.Length > 160 || cursor?.Length > 1024) throw new BusinessException(NotificationErrorCodes.HistoryInvalid);
		var key = string.IsNullOrWhiteSpace(eventKey) ? null : catalogue.Get(eventKey).EventKey;
		var protector = protection.CreateProtector("Student.Notification.HistoryCursor.v1", tenantId.ToString("N"), actorId.ToString("N"), key ?? "(all)");
		var before = ReadCursor(protector, cursor);
		var candidates = await ReadCandidatesAsync(tenantId, scope, key);
		var visible = new List<AcademicNotificationRecentDeliveryDto>(pageSize);
		var sourceCache = new StudentNotificationHistorySources.AccessCache();
		while (true)
		{
			var scan = before == null ? candidates : candidates.Where(x => x.CreatedAt < before.CreatedAt ||
				x.CreatedAt == before.CreatedAt && x.Id.CompareTo(before.OperationId) < 0);
			var batch = await AsyncExecuter.ToListAsync(scan.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Take(scanSize), cancellationToken);
			var leaveIds = batch.Where(x => x.SourceType == StudentNotificationEventKeys.LeaveSource).Select(x => x.SourceId).Distinct().ToArray();
			var allowed = await sources.AuthorizeDatedLeavesAsync(tenantId, scope, leaveIds, sourceCache, cancellationToken);
			foreach (var row in batch)
			{
				if (row.SourceType == StudentNotificationEventKeys.LeaveSource && !allowed.Contains(row.SourceId)) continue;
				if (!await CanReadDatedSourceAsync(tenantId, scope, row, sourceCache, cancellationToken)) continue;
				if (visible.Count == pageSize)
				{
					var last = visible[^1];
					return new(visible, protector.Protect(JsonSerializer.Serialize(new Cursor(last.CreatedAt.UtcDateTime, last.OperationId))));
				}
				visible.Add(new(row.Id, row.EventKey, row.SourceType, row.SourceId, AcademicNotificationHistoryRows.Utc(row.CreatedAt), true));
			}
			if (batch.Count < scanSize) return new(visible, null);
			before = new(batch[^1].CreatedAt, batch[^1].Id);
		}
	}

	public virtual async Task<AcademicNotificationOperationStatusDto> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default)
	{
		var (tenantId, _, scope) = await access.RequireAsync(StudentNotificationStaffAccess.View, cancellationToken);
		var operation = await RequireOperationAsync(tenantId, scope, operationId, cancellationToken);
		var intentQuery = await ReadIntentsAsync(tenantId, operation);
		var recorded = await AsyncExecuter.ToListAsync(intentQuery.Select(x => new { x.Id, x.Status, x.ErrorCode }), cancellationToken);
		var deliveries = await history.GetCountsAsync(tenantId, recorded.Select(x => x.Id).ToArray(), cancellationToken);
		var excluded = await history.CountExcludedAsync(tenantId, [operation.Id], cancellationToken);
		var outcomes = recorded.GroupBy(x => (x.Status, Reason: AcademicNotificationHistoryRows.SafeReason(x.ErrorCode)))
			.Select(group => new AcademicNotificationIntentCountDto(group.Key.Status, group.Key.Reason, group.Count()))
			.OrderBy(x => x.Status).ThenBy(x => x.ReasonCode, StringComparer.Ordinal).ToArray();
		return new(operation.Id, operation.EventKey, operation.SourceType, operation.SourceId, operation.Status, false,
			AcademicNotificationHistoryRows.Utc(operation.CreatedAt), operation.PublishedAt, operation.ScheduledAt, null, deliveries, outcomes, excluded);
	}

	public virtual async Task<PagedResultDto<AcademicNotificationHistoryItemDto>> GetHistoryAsync(GetAcademicNotificationHistoryDto input,
		CancellationToken cancellationToken = default)
	{
		var (tenantId, _, scope) = await access.RequireAsync(StudentNotificationStaffAccess.View, cancellationToken);
		if (input.OperationId is not Guid id || id == Guid.Empty || input.SourceId == Guid.Empty || input.SkipCount < 0 ||
			input.MaxResultCount is < 1 or > 100 || input.State.HasValue && !Enum.IsDefined(input.State.Value))
			throw new BusinessException(NotificationErrorCodes.HistoryInvalid);
		var definition = catalogue.Get(input.EventKey);
		var operation = await RequireOperationAsync(tenantId, scope, id, cancellationToken);
		if (operation.EventKey != definition.EventKey || operation.SourceType != input.SourceType || operation.SourceId != input.SourceId)
			throw new EntityNotFoundException(typeof(CommunicationCampaign), id);
		var owned = await ReadIntentsAsync(tenantId, operation);
		var ids = await AsyncExecuter.ToListAsync(owned.Select(x => x.Id), cancellationToken);
		var page = await history.GetPageAsync(tenantId, ids.ToArray(), [id], definition, input, cancellationToken);
		return new(page.TotalCount, page.Items.Select(x => x with { RecipientId = null, RecipientUserId = null }).ToArray());
	}

	private async Task<Candidate> RequireOperationAsync(Guid tenantId, UserScopeContext scope, Guid id, CancellationToken cancellationToken)
	{
		var candidates = await ReadCandidatesAsync(tenantId, scope, eventKey: null);
		var operation = await AsyncExecuter.SingleOrDefaultAsync(candidates.Where(x => x.Id == id), cancellationToken)
			?? throw new EntityNotFoundException(typeof(CommunicationCampaign), id);
		var sourceCache = new StudentNotificationHistorySources.AccessCache();
		if (operation.SourceType == StudentNotificationEventKeys.LeaveSource &&
			!(await sources.AuthorizeDatedLeavesAsync(tenantId, scope, [operation.SourceId], sourceCache, cancellationToken)).Contains(operation.SourceId))
			throw new EntityNotFoundException(typeof(CommunicationCampaign), id);
		if (!await CanReadDatedSourceAsync(tenantId, scope, operation, sourceCache, cancellationToken))
			throw new EntityNotFoundException(typeof(CommunicationCampaign), id);
		return operation;
	}

	private async Task<IQueryable<Candidate>> ReadCandidatesAsync(Guid tenantId, UserScopeContext scope, string? eventKey)
	{
		var canViewAttendance = await sources.CanViewAttendanceAsync();
		var dayIds = await sources.ReadableDaysAsync(tenantId, canViewAttendance);
		var leaveIds = await sources.ReadableLeavesAsync(tenantId, scope);
		var owned = (await campaigns.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted &&
			x.SourceModule == CommunicationSourceModule.Student && x.CampaignType == NotificationCampaignTypes.Student && !x.ApprovalRequired);
		var allIntents = (await intents.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted);
		var definitions = catalogue.GetAll().Where(x => eventKey == null || x.EventKey == eventKey).ToLookup(x => x.SourceType);
		var attendanceEvents = definitions[StudentNotificationEventKeys.AttendanceSource].Select(x => x.EventKey).ToArray();
		var leaveEvents = definitions[StudentNotificationEventKeys.LeaveSource].Select(x => x.EventKey).ToArray();
		var canReadRegisters = canViewAttendance && definitions.Contains(StudentNotificationEventKeys.RegisterSource);
		var canReadDigests = definitions.Contains(StudentNotificationEventKeys.DigestSource) && await sources.CanViewReportsAsync();
		var registrationIds = owned.Where(_ => false).Select(item => item.Id);
		var caseIds = registrationIds;
		var deliveryIds = registrationIds;
		if (definitions.Contains(StudentNotificationEventKeys.ParentRegistrationSource) &&
			await permissions.IsGrantedAsync(StudentLifecycleNotificationAudience.PermissionFor(StudentNotificationEventKeys.ParentRegistrationSource)))
		{
			var applicationIds = (await admissions.GetScopedApplicationsAsync()).Select(item => item.Id);
			registrationIds = (await lifecycleRecords.RegistrationsAsync(tenantId)).Where(grant => applicationIds.Contains(grant.ApplicationId)).Select(grant => grant.Id);
		}
		if ((definitions.Contains(StudentNotificationEventKeys.OnboardingCaseSource) || definitions.Contains(StudentNotificationEventKeys.OnboardingLoginDeliverySource)) &&
			await permissions.IsGrantedAsync(StudentLifecycleNotificationAudience.PermissionFor(StudentNotificationEventKeys.OnboardingCaseSource)))
		{
			var scoped = await lifecycleAudience.ReadableCasesAsync(tenantId, scope);
			if (definitions.Contains(StudentNotificationEventKeys.OnboardingCaseSource)) caseIds = scoped.Select(item => item.Id);
			if (definitions.Contains(StudentNotificationEventKeys.OnboardingLoginDeliverySource))
				deliveryIds = (await lifecycleRecords.DeliveriesAsync(tenantId)).Where(request =>
					scoped.Any(item => item.Id == request.CaseId && item.StudentId == request.StudentId)).Select(request => request.Id);
		}
		return (from operation in owned
			join intent in allIntents on (Guid?)operation.Id equals intent.CampaignId
			let dated = intent.SourceType == StudentNotificationEventKeys.RegisterSource || intent.SourceType == StudentNotificationEventKeys.DigestSource
			where operation.SourceEntityId == intent.SourceId && operation.SourceEntityType == intent.SourceType &&
				intent.Origin == NotificationIntentOrigin.Automatic &&
				(intent.SourceType == StudentNotificationEventKeys.AttendanceSource && Enumerable.Contains(attendanceEvents, intent.EventKey) && dayIds.Contains(intent.SourceId) ||
					intent.SourceType == StudentNotificationEventKeys.LeaveSource && Enumerable.Contains(leaveEvents, intent.EventKey) && leaveIds.Contains(intent.SourceId) ||
					canReadRegisters && intent.SourceType == StudentNotificationEventKeys.RegisterSource && intent.EventKey == StudentNotificationEventKeys.RegisterUnsubmitted ||
					canReadDigests && intent.SourceType == StudentNotificationEventKeys.DigestSource && intent.EventKey == StudentNotificationEventKeys.LowAttendanceDigest ||
					intent.SourceType == StudentNotificationEventKeys.ParentRegistrationSource && intent.EventKey == StudentNotificationEventKeys.ParentRegistrationReadyForReview && registrationIds.Contains(intent.SourceId) ||
					intent.SourceType == StudentNotificationEventKeys.OnboardingCaseSource && intent.EventKey == StudentNotificationEventKeys.OnboardingCaseReady && caseIds.Contains(intent.SourceId) ||
					intent.SourceType == StudentNotificationEventKeys.OnboardingLoginDeliverySource && intent.EventKey == StudentNotificationEventKeys.OnboardingLoginDeliveryFailed && deliveryIds.Contains(intent.SourceId)) &&
				!allIntents.Any(other => other.CampaignId == operation.Id && (other.SourceType != intent.SourceType ||
					other.SourceId != intent.SourceId || other.EventKey != intent.EventKey || other.Origin != intent.Origin ||
					dated && other.SourceRevision != intent.SourceRevision))
			select new Candidate {
				Id = operation.Id, EventKey = intent.EventKey, SourceType = intent.SourceType, SourceId = intent.SourceId,
				DatedSourceRevision = dated ? intent.SourceRevision : null,
				Status = operation.Status, CreatedAt = operation.CreationTime, PublishedAt = operation.PublishedAt, ScheduledAt = operation.ScheduledAt
			}).Distinct();
	}

	private Task<bool> CanReadDatedSourceAsync(Guid tenantId, UserScopeContext scope, Candidate row,
		StudentNotificationHistorySources.AccessCache cache, CancellationToken cancellationToken) =>
		row.SourceType is StudentNotificationEventKeys.RegisterSource or StudentNotificationEventKeys.DigestSource
			? sources.CanReadDatedClassAsync(tenantId, scope, row.SourceId, row.SourceType, row.DatedSourceRevision, cache, cancellationToken)
			: Task.FromResult(true);

	private async Task<IQueryable<NotificationIntent>> ReadIntentsAsync(Guid tenantId, Candidate candidate) =>
		(await intents.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted && x.Origin == NotificationIntentOrigin.Automatic &&
			x.CampaignId == candidate.Id && x.EventKey == candidate.EventKey && x.SourceType == candidate.SourceType && x.SourceId == candidate.SourceId &&
			(candidate.DatedSourceRevision == null || x.SourceRevision == candidate.DatedSourceRevision));

	private static Cursor? ReadCursor(IDataProtector protector, string? cursor)
	{
		if (string.IsNullOrEmpty(cursor)) return null;
		try
		{
			var value = JsonSerializer.Deserialize<Cursor>(protector.Unprotect(cursor));
			if (value != null && value.OperationId != Guid.Empty && value.CreatedAt != default) return value;
		}
		catch (Exception error) when (error is CryptographicException or JsonException) { }
		throw new BusinessException(NotificationErrorCodes.HistoryInvalid);
	}
}
