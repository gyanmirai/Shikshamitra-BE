using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionReportApplicationReader
{
	private static readonly string[] ApplicationColumns =
	[
		AdmissionReportColumns.StudentNumber, AdmissionReportColumns.Student, "Class", "Offering",
		"Current stage", AdmissionReportColumns.Status,
		AdmissionReportColumns.LastHandledBy, "Started date", "Submitted date", "Pending with", "Next action"
	];

	public async Task<AdmissionReportPreviewDto> ReadApplicationsAsync(AdmissionReportInput input)
	{
		var tenantId = CurrentTenant.Id;
		var filters = input.ApplicationFilters;
		var userQuery = (await _users.GetQueryableAsync()).Where(row => row.TenantId == tenantId);
		var staffActions = (await _activities.GetQueryableAsync()).Where(item => item.TenantId == tenantId && item.CreatorId.HasValue &&
			!item.ActivityType.StartsWith("Inquiry") && !item.ActivityType.EndsWith("Downloaded") &&
			item.ActivityType != "ParentRegistrationReadyForReview");
		var applications = await GetApplicationsAsync(input);
		var rows = await WithApplicantAsync(applications);
		var currentStages = await GetApplicationStagesAsync();
		Guid[] parentApplicationIds = [];
		var query = from row in rows
			join stage in currentStages on new { ApplicationId = row.Application.Id, StageId = row.Application.CurrentStageInstanceId }
				equals new { stage.ApplicationId, stage.StageId } into matchedStages
			from stage in matchedStages.DefaultIfEmpty()
			join owner in userQuery on row.Application.AssignedCounsellorId equals (Guid?)owner.Id into matchedUsers
			from owner in matchedUsers.DefaultIfEmpty()
			let handlingId = staffActions.Where(item => item.ApplicationId == row.Application.Id)
				.OrderByDescending(item => item.OccurredAt).ThenByDescending(item => item.Id)
				.Select(item => (Guid?)item.Id).FirstOrDefault()
			let handlerId = staffActions.Where(item => item.Id == handlingId).Select(item => item.CreatorId).FirstOrDefault()
			let handlerName = userQuery.Where(user => user.Id == handlerId)
				.Select(user => ((user.Name ?? "") + " " + (user.Surname ?? "")).Trim()).FirstOrDefault()
			let registrationDraft = row.Application.Status == AdmissionApplicationStatus.Draft &&
				stage.StageId.HasValue && stage.StageType == AdmissionWorkflowStageType.Form &&
				stage.StageStatus == AdmissionRuntimeStageStatus.Active && stage.WorkflowStatus == AdmissionWorkflowInstanceStatus.Active
			select new ApplicationRow
			{
				Id = row.Application.Id,
				Number = row.Application.ApplicationNumber,
				ApplicantName = row.ApplicantName,
				ClassName = row.ClassName,
				OfferingName = row.OfferingName,
				Status = row.Application.Status,
				StageName = stage.StageName,
				StageCode = stage.StageCode,
				StageType = stage.StageType,
				LegacyAssignedStaff = owner == null ? null : ((owner.Name ?? "") + " " + (owner.Surname ?? "")).Trim(),
				HandlerId = handlerId,
				HandlerName = handlerName,
				HandlerMetadata = handlerName == null || handlerName == ""
					? staffActions.Where(item => item.Id == handlingId).Select(item => item.MetadataJson).FirstOrDefault()
					: null,
				StartedAt = row.Application.CreationTime,
				SubmittedAt = row.FirstSubmittedAt,
				IsRegistrationDraft = registrationDraft,
				CanAwaitParent = registrationDraft && !row.Application.SubmittedAt.HasValue,
				WithParent = Enumerable.Contains(parentApplicationIds, row.Application.Id)
			};
		var statuses = AdmissionReportCriteria.Selected(filters?.Statuses, input.ApplicationStatus);
		if (statuses.Length > 0) query = query.Where(row => Enumerable.Contains(statuses, (int)row.Status));
		if (filters?.StageNames is { } stageNames)
		{
			if (stageNames.Length > 0)
				query = query.Where(row => row.StageName != null && Enumerable.Contains(stageNames, row.StageName));
		}
		else if (input.Stage is { } stageFilter)
		{
			stageFilter = stageFilter.ToLowerInvariant();
			query = query.Where(row => row.StageCode != null && row.StageCode.ToLower().Contains(stageFilter) ||
				row.StageName != null && row.StageName.ToLower().Contains(stageFilter));
		}
		if (input.Search is { } search)
		{
			search = search.ToLowerInvariant();
			query = query.Where(row => row.Number.ToLower().Contains(search) || row.ApplicantName.ToLower().Contains(search) ||
				row.ClassName != null && row.ClassName.ToLower().Contains(search) || row.OfferingName.ToLower().Contains(search) ||
				row.LegacyAssignedStaff != null && row.LegacyAssignedStaff.ToLower().Contains(search));
		}
		var (start, end) = AdmissionReportCriteria.LocalWindow(input);
		if (start.HasValue || end.HasValue)
		{
			var dateFields = filters?.DateFields ?? [input.DateBy ?? "started"];
			var byStarted = dateFields.Length == 0 || dateFields.Contains("started");
			var bySubmitted = dateFields.Length == 0 || dateFields.Contains("submitted");
			query = query.Where(row =>
				byStarted && (!start.HasValue || row.StartedAt >= start) && (!end.HasValue || row.StartedAt < end) ||
				bySubmitted && row.SubmittedAt.HasValue && (!start.HasValue || row.SubmittedAt >= start) &&
				(!end.HasValue || row.SubmittedAt < end));
		}
		var candidates = query.Where(row => row.CanAwaitParent).Select(row => row.Id);
		var pending = filters?.PendingWith ?? (input.PendingWith is { } legacyPending ? [legacyPending] : []);
		var parent = pending.Contains("parent");
		var staff = pending.Contains("staff");
		// Capability needs to be known before paging only when it changes membership or ordering.
		var checkBeforePaging = parent != staff || SortBy(input.Sorting, "startedat").Column == "pendingwith";
		if (checkBeforePaging)
			parentApplicationIds = await _parentAccess.GetWritableInitialApplicationIdsAsync(candidates);
		if (parent && staff) query = query.Where(row => row.IsRegistrationDraft);
		else if (parent) query = query.Where(row => row.WithParent);
		else if (staff) query = query.Where(row => row.IsRegistrationDraft && !row.WithParent);
		var (total, page) = await ReadPageAsync(SortApplicationRows(query, input.Sorting), input);
		if (!checkBeforePaging)
		{
			var eligibleIds = page.Where(row => row.CanAwaitParent).Select(row => row.Id).ToArray();
			if (eligibleIds.Length > 0)
			{
				var writable = (await _parentAccess.GetWritableInitialApplicationIdsAsync(
					candidates.Where(id => Enumerable.Contains(eligibleIds, id)))).ToHashSet();
				foreach (var row in page) row.WithParent = writable.Contains(row.Id);
			}
		}
		return new AdmissionReportPreviewDto
		{
			Columns = [.. ApplicationColumns],
			TotalCount = total,
			Rows = page.Select(MapApplicationRow).ToList(),
			SubjectIds = page.Select(row => row.Id).ToList()
		};
	}

	internal async Task<List<AdmissionReportStageOptionDto>> ReadStageOptionsAsync(Guid academicYearId)
	{
		var applications = await GetApplicationsAsync(new() { AcademicYearId = academicYearId });
		var stages = await GetApplicationStagesAsync();
		var options = from row in applications
			join stage in stages on new { ApplicationId = row.Application.Id, StageId = row.Application.CurrentStageInstanceId }
				equals new { stage.ApplicationId, stage.StageId }
			where stage.StageName != null && stage.StageName != ""
			select new { OfferingId = row.Application.AdmissionOfferingId, Name = stage.StageName };
		return (await AsyncExecuter.ToListAsync(options.Distinct().OrderBy(row => row.Name).ThenBy(row => row.OfferingId)))
			.Select(row => new AdmissionReportStageOptionDto(row.OfferingId, row.Name!)).ToList();
	}

	private async Task<IQueryable<ReportStage>> GetApplicationStagesAsync()
	{
		var tenantId = CurrentTenant.Id;
		var stageQuery = await _stages.GetQueryableAsync();
		var workflowQuery = await _workflows.GetQueryableAsync();
		return from stage in stageQuery
			join workflow in workflowQuery on stage.WorkflowInstanceId equals workflow.Id
			where stage.TenantId == tenantId && workflow.TenantId == tenantId
			select new ReportStage
			{
				ApplicationId = workflow.ApplicationId,
				StageId = stage.Id,
				StageName = stage.Name,
				StageCode = stage.Code,
				StageType = stage.StageType,
				StageStatus = stage.Status,
				WorkflowStatus = workflow.Status
			};
	}

	private static IOrderedQueryable<ApplicationRow> SortApplicationRows(IQueryable<ApplicationRow> query, string? sorting)
	{
		var (column, descending) = SortBy(sorting, "startedat");
		var sorted = column switch
		{
			"studentnumber" or "applicationnumber" => descending ? query.OrderByDescending(row => row.Number) : query.OrderBy(row => row.Number),
			"student" or "applicantname" => descending ? query.OrderByDescending(row => row.ApplicantName) : query.OrderBy(row => row.ApplicantName),
			"class" or "standardname" => descending ? query.OrderByDescending(row => row.ClassName) : query.OrderBy(row => row.ClassName),
			"offering" => descending ? query.OrderByDescending(row => row.OfferingName) : query.OrderBy(row => row.OfferingName),
			"stage" or "currentstage" => descending ? query.OrderByDescending(row => row.StageName) : query.OrderBy(row => row.StageName),
			"status" or "applicationstatus" => descending ? query.OrderByDescending(row => row.Status) : query.OrderBy(row => row.Status),
			"lasthandledby" => descending ? query.OrderByDescending(row => row.HandlerName) : query.OrderBy(row => row.HandlerName),
			"assignedstaff" => descending ? query.OrderByDescending(row => row.LegacyAssignedStaff) : query.OrderBy(row => row.LegacyAssignedStaff),
			"submittedat" or "submitteddate" => descending ? query.OrderByDescending(row => row.SubmittedAt) : query.OrderBy(row => row.SubmittedAt),
			"pendingwith" => descending ? query.OrderByDescending(row => !row.IsRegistrationDraft ? 0 : row.WithParent ? 1 : 2)
				: query.OrderBy(row => !row.IsRegistrationDraft ? 0 : row.WithParent ? 1 : 2),
			"startedat" or "starteddate" or "creationtime" when !descending => query.OrderBy(row => row.StartedAt),
			_ => query.OrderByDescending(row => row.StartedAt)
		};
		return sorted.ThenBy(row => row.Id);
	}

	private static Dictionary<string, string?> MapApplicationRow(ApplicationRow row) => new()
	{
		[AdmissionReportColumns.StudentNumber] = row.Number,
		[AdmissionReportColumns.Student] = row.ApplicantName,
		["Class"] = row.ClassName,
		["Offering"] = row.OfferingName,
		["Current stage"] = row.StageName,
		[AdmissionReportColumns.Status] = row.Status switch
		{
			AdmissionApplicationStatus.InReview => "In review",
			AdmissionApplicationStatus.OfferAccepted => "Offer accepted",
			AdmissionApplicationStatus.OfferDeclined => "Offer declined",
			AdmissionApplicationStatus.AdmissionFinalized => "Admission finalized",
			_ => row.Status.ToString()
		},
		[AdmissionReportColumns.LastHandledBy] = string.IsNullOrWhiteSpace(row.HandlerName)
			? StudentJourneyActorMetadata.Name(row.HandlerMetadata) ?? (row.HandlerId.HasValue ? "Staff name unavailable" : null)
			: row.HandlerName,
		["Started date"] = SchoolDate(row.StartedAt),
		["Submitted date"] = SchoolDate(row.SubmittedAt),
		["Pending with"] = row.IsRegistrationDraft ? (row.WithParent ? "Parent" : "Staff") : null,
		["Next action"] = NextAction(row)
	};

	private static string? NextAction(ApplicationRow row)
	{
		if (row.Status is AdmissionApplicationStatus.Rejected or AdmissionApplicationStatus.Withdrawn or
			AdmissionApplicationStatus.AdmissionFinalized or AdmissionApplicationStatus.Enrolled) return null;
		if (row.WithParent) return "Complete and hand in Registration";
		if (row.IsRegistrationDraft) return "Review and submit Registration";
		if (row.StageType is { } stageType)
			return AdmissionWorkflowStageTypeRegistry.Find(stageType)?.NextRequiredAction ?? "Review the current step";
		return row.Status is AdmissionApplicationStatus.Approved or AdmissionApplicationStatus.OfferAccepted
			? "Review readiness and finalize admission"
			: "Open the application to review its workflow";
	}

	private sealed class ReportStage
	{
		public Guid ApplicationId { get; init; }
		public Guid? StageId { get; init; }
		public string? StageName { get; init; }
		public string? StageCode { get; init; }
		public AdmissionWorkflowStageType? StageType { get; init; }
		public AdmissionRuntimeStageStatus? StageStatus { get; init; }
		public AdmissionWorkflowInstanceStatus? WorkflowStatus { get; init; }
	}

	private sealed class ApplicationRow
	{
		public Guid Id { get; init; }
		public string Number { get; init; } = "";
		public string ApplicantName { get; init; } = "";
		public string? ClassName { get; init; }
		public string OfferingName { get; init; } = "";
		public AdmissionApplicationStatus Status { get; init; }
		public string? StageName { get; init; }
		public string? StageCode { get; init; }
		public AdmissionWorkflowStageType? StageType { get; init; }
		public string? LegacyAssignedStaff { get; init; }
		public Guid? HandlerId { get; init; }
		public string? HandlerName { get; init; }
		public string? HandlerMetadata { get; init; }
		public DateTime StartedAt { get; init; }
		public DateTime? SubmittedAt { get; init; }
		public bool IsRegistrationDraft { get; init; }
		public bool CanAwaitParent { get; init; }
		public bool WithParent { get; set; }
	}
}
