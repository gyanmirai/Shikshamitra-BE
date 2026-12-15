using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionAssessmentPlanningService
{
	public async Task<AdmissionAssessmentSlotOccupancyDto> GetSlotAssignmentOccupancyAsync(AdmissionAssessmentSlotAssignmentPreviewInput input)
	{
		var stageIds = ValidateSelectedStages(input.StageInstanceIds);
		var tenantId = RequireSlotAssignmentSelection(input);
		if (!await AsyncExecuter.AnyAsync(await GetAssignmentSlotQueryAsync(tenantId, input.SlotId)))
			throw new EntityNotFoundException(typeof(AdmissionAssessmentSlotTemplate), input.SlotId);
		if (!await rooms.AnyAsync(item => item.Id == input.RoomId && item.TenantId == tenantId))
			throw new EntityNotFoundException(typeof(Room), input.RoomId);

		await GetSelectedSlotScopesAsync(stageIds);
		var existing = await GetAssignedSlotSessionAsync(tenantId, input);
		return new() { BookedCount = existing?.BookedCount ?? 0 };
	}

	public async Task<AdmissionAssessmentSessionPreviewDto> PreviewSlotAssignmentAsync(AdmissionAssessmentSlotAssignmentPreviewInput input)
	{
		var stageIds = ValidateSelectedStages(input.StageInstanceIds);
		var (sessionInput, plan) = await PrepareSlotAssignmentAsync(input, stageIds);
		plan.Preview.ScheduledStartsAt = sessionInput.StartsAt;
		plan.Preview.ScheduledEndsAt = sessionInput.EndsAt;
		plan.Preview.Items = plan.Candidates;
		plan.Preview.TotalCount = plan.Candidates.Count;
		return plan.Preview;
	}

	[UnitOfWork(true)]
	public async Task<AdmissionAssessmentSessionConfirmationDto> ConfirmSlotAssignmentAsync(AdmissionAssessmentSlotAssignmentConfirmInput input)
	{
		if (CurrentTenant.Id == null)
			throw AdmissionAssessmentSchedulingService.Invalid("Choose a school before assigning an assessment slot.");
		if (input.IdempotencyKey == Guid.Empty || input.Bookings is not { Count: >= 1 and <= 200 } ||
			input.Bookings.Any(item => item == null || item.ApplicationId == Guid.Empty || string.IsNullOrWhiteSpace(item.ConcurrencyStamp)) ||
			input.Bookings.Select(item => item.ApplicationId).Distinct().Count() != input.Bookings.Count)
			throw AdmissionAssessmentSchedulingService.Invalid("Confirm up to 200 distinct applicants with their current versions.");
		var stageIds = ValidateSelectedStages(input.Bookings.Select(item => item.StageInstanceId).ToArray());
		await LazyServiceProvider.LazyGetRequiredService<AdmissionVersionDeploymentService>().LockAsync();
		await resourceLock.AcquireAsync(CurrentTenant.Id, input.Bookings.Select(item => item.ApplicationId)
			.Append(input.IdempotencyKey).Append(input.SlotId).Append(input.RoomId).Append(input.InterviewerId.GetValueOrDefault()));
		var requestFingerprint = Hash("slot-assignment:" + JsonSerializer.Serialize(input));
		var replay = await ReadConfirmationReplayAsync(input.IdempotencyKey, requestFingerprint);
		if (replay != null) return replay;

		var (sessionInput, plan) = await PrepareSlotAssignmentAsync(input, stageIds);
		return await SaveConfirmationAsync(sessionInput, plan, input.PreviewFingerprint, input.Bookings,
			input.IdempotencyKey, requestFingerprint, input.SlotId);
	}

	private async Task<(AdmissionAssessmentSessionInput Session, Plan Plan)> PrepareSlotAssignmentAsync(
		AdmissionAssessmentSlotAssignmentInput input, Guid[] selectedStages)
	{
		var tenantId = RequireSlotAssignmentSelection(input);
		var template = await AsyncExecuter.FirstOrDefaultAsync((await GetAssignmentSlotQueryAsync(tenantId, input.SlotId))
			.Select(item => new { item.Id, item.Name, item.AssessmentType, item.StartsAt, item.EndsAt, item.ConcurrencyStamp }));
		if (template == null)
			throw new EntityNotFoundException(typeof(AdmissionAssessmentSlotTemplate), input.SlotId);

		var zone = AdmissionAssessmentSchedulingService.SchoolTimeZone();
		var existing = await GetAssignedSlotSessionAsync(tenantId, input);
		if (existing != null && (existing.SessionType != template.AssessmentType || existing.InterviewerId != input.InterviewerId))
			throw AdmissionAssessmentSchedulingService.Invalid("This slot already has an assignment with a different assessment type or interviewer in this room on this date.");

		var links = await GetSelectedSlotScopesAsync(selectedStages);
		if (existing != null)
			links.AddRange(existing.Scopes.Select(link => (link.AdmissionOfferingId, link.WorkflowStageDefinitionId)));
		var scopes = links.Distinct().OrderBy(link => link.OfferingId).ThenBy(link => link.StageId)
			.Select(link => new AdmissionAssessmentSessionScopeInput { AdmissionOfferingId = link.OfferingId, WorkflowStageDefinitionId = link.StageId }).ToList();
		var start = existing?.StartsAt ?? TimeZoneInfo.ConvertTimeToUtc(input.Date.ToDateTime(template.StartsAt), zone);
		var end = existing?.EndsAt ?? TimeZoneInfo.ConvertTimeToUtc(input.Date.ToDateTime(template.EndsAt), zone);
		var isIndividual = template.AssessmentType == "individualInterview";
		var duration = isIndividual ? (int?)AdmissionAssessmentSlotTemplate.InterviewMinutes : null;
		var capacity = existing?.Capacity ?? (isIndividual
			? (int)((end - start).TotalMinutes / AdmissionAssessmentSlotTemplate.InterviewMinutes)
			: Math.Min(10000, AdmissionAssessmentSchedulingService.UsableCapacity(await rooms.GetAsync(input.RoomId))));
		var session = new AdmissionAssessmentSessionInput
		{
			Name = existing?.Name ?? template.Name,
			StartsAt = AdmissionAssessmentSessionService.ToUtcOffset(start),
			EndsAt = AdmissionAssessmentSessionService.ToUtcOffset(end),
			SessionType = template.AssessmentType,
			RoomId = input.RoomId,
			InterviewerId = input.InterviewerId,
			Capacity = capacity,
			SlotDurationMinutes = existing?.SlotDurationMinutes ?? duration,
			BreakMinutes = existing?.BreakMinutes ?? (isIndividual ? 0 : null),
			Scopes = scopes,
		};
		var plan = await PrepareAsync(session, existing?.Id, existing?.ConcurrencyStamp,
			selectedStageIds: selectedStages, slotTemplateId: template.Id);
		plan.Preview.PreviewFingerprint = Hash($"{template.Id}:{template.ConcurrencyStamp}:{plan.Preview.PreviewFingerprint}");
		return (session, plan);
	}

	private Guid RequireSlotAssignmentSelection(AdmissionAssessmentSlotAssignmentInput input)
	{
		var tenantId = CurrentTenant.Id ??
			throw AdmissionAssessmentSchedulingService.Invalid("Choose a school before assigning an assessment slot.");
		if (input.SlotId == Guid.Empty || input.RoomId == Guid.Empty || input.Date <= DateOnly.MinValue || input.Date == DateOnly.MaxValue)
			throw AdmissionAssessmentSchedulingService.Invalid("Choose a slot, date and room.");
		return tenantId;
	}

	private async Task<IQueryable<AdmissionAssessmentSlotTemplate>> GetAssignmentSlotQueryAsync(Guid tenantId, Guid slotId)
	{
		var templates = LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionAssessmentSlotTemplate, Guid>>();
		return (await templates.GetQueryableAsync()).Where(item => item.Id == slotId && item.TenantId == tenantId);
	}

	private async Task<AdmissionAssessmentSession?> GetAssignedSlotSessionAsync(Guid tenantId, AdmissionAssessmentSlotAssignmentInput input)
	{
		var existingId = await FindSlotSessionIdAsync(tenantId, input.SlotId, input.RoomId, input.Date);
		return existingId.HasValue ? await sessionService.GetAsync(existingId.Value, requireAll: true) : null;
	}

	private async Task<Guid?> FindSlotSessionIdAsync(Guid? tenantId, Guid templateId, Guid roomId, DateOnly date, Guid? ignoreId = null)
	{
		var zone = AdmissionAssessmentSchedulingService.SchoolTimeZone();
		var dayStart = TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), zone);
		var dayEnd = TimeZoneInfo.ConvertTimeToUtc(date.AddDays(1).ToDateTime(TimeOnly.MinValue), zone);
		return await AsyncExecuter.FirstOrDefaultAsync((await sessions.GetQueryableAsync())
			.Where(item => item.TenantId == tenantId && item.SlotTemplateId == templateId && item.RoomId == roomId &&
				item.StartsAt >= dayStart && item.StartsAt < dayEnd && !item.IsCancelled && item.Id != ignoreId)
			.OrderBy(item => item.StartsAt).ThenBy(item => item.Id).Select(item => (Guid?)item.Id));
	}

	private async Task<List<(Guid OfferingId, Guid StageId)>> GetSelectedSlotScopesAsync(Guid[] stageIds)
	{
		var accessService = LazyServiceProvider.LazyGetRequiredService<AdmissionApplicationScopeAccessService>();
		var query = from application in await accessService.GetScopedApplicationsAsync()
			join stage in await stages.GetQueryableAsync() on application.CurrentStageInstanceId equals stage.Id
			where Enumerable.Contains(stageIds, stage.Id)
			select new { Stage = stage.Id, application.AdmissionOfferingId, Definition = stage.DefinitionStageId };
		var rows = await AsyncExecuter.ToListAsync(query);
		if (rows.Select(row => row.Stage).Distinct().Count() != stageIds.Length)
			throw AdmissionAssessmentSchedulingService.Invalid("One or more selected students are no longer available for assessment.");
		return rows.Select(row => (row.AdmissionOfferingId, row.Definition)).Distinct().ToList();
	}

	private static Guid[] ValidateSelectedStages(IReadOnlyCollection<Guid>? stageIds)
	{
		if (stageIds is not { Count: >= 1 and <= 200 } || stageIds.Any(id => id == Guid.Empty) ||
			stageIds.Distinct().Count() != stageIds.Count)
			throw AdmissionAssessmentSchedulingService.Invalid("Select up to 200 distinct assessment stages.");
		return stageIds.ToArray();
	}
}
