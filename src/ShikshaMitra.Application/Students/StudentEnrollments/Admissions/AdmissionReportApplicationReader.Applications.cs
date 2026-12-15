using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionReportApplicationReader
{
	private static readonly string[] ApplicationColumns =
	[
		"Application number", "Applicant name", "Class", "Offering", "Current stage", "Application status",
		"Assigned staff", "Started date", "Submitted date", "Pending with", "Next action"
	];

	public async Task<AdmissionReportPreviewDto> ReadApplicationsAsync(AdmissionReportInput input)
	{
		var tenantId = CurrentTenant.Id;
		var userQuery = (await _users.GetQueryableAsync()).Where(row => row.TenantId == tenantId);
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
				AssignedStaff = owner == null ? null : ((owner.Name ?? "") + " " + (owner.Surname ?? "")).Trim(),
				StartedAt = row.Application.CreationTime,
				SubmittedAt = row.FirstSubmittedAt,
				IsRegistrationDraft = registrationDraft,
				CanAwaitParent = registrationDraft && !row.Application.SubmittedAt.HasValue,
				WithParent = Enumerable.Contains(parentApplicationIds, row.Application.Id)
			};
		if (input.ApplicationStatus.HasValue) query = query.Where(row => (int)row.Status == input.ApplicationStatus.Value);
		if (input.Stage is { } stageFilter)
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
				row.AssignedStaff != null && row.AssignedStaff.ToLower().Contains(search));
		}
		var (start, end) = AdmissionReportCriteria.LocalWindow(input);
		if (input.DateBy == "submitted")
		{
			if (start.HasValue) query = query.Where(row => row.SubmittedAt >= start);
			if (end.HasValue) query = query.Where(row => row.SubmittedAt < end);
		}
		else
		{
			if (start.HasValue) query = query.Where(row => row.StartedAt >= start);
			if (end.HasValue) query = query.Where(row => row.StartedAt < end);
		}
		var candidates = query.Where(row => row.CanAwaitParent).Select(row => row.Id);
		// Capability needs to be known before paging only when it changes membership or ordering.
		var checkBeforePaging = input.PendingWith != null || SortBy(input.Sorting, "startedat").Column == "pendingwith";
		if (checkBeforePaging)
			parentApplicationIds = await _parentAccess.GetWritableInitialApplicationIdsAsync(candidates);
		query = input.PendingWith switch
		{
			"parent" => query.Where(row => row.WithParent),
			"staff" => query.Where(row => row.IsRegistrationDraft && !row.WithParent),
			_ => query
		};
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
			"applicationnumber" => descending ? query.OrderByDescending(row => row.Number) : query.OrderBy(row => row.Number),
			"applicantname" => descending ? query.OrderByDescending(row => row.ApplicantName) : query.OrderBy(row => row.ApplicantName),
			"class" or "standardname" => descending ? query.OrderByDescending(row => row.ClassName) : query.OrderBy(row => row.ClassName),
			"offering" => descending ? query.OrderByDescending(row => row.OfferingName) : query.OrderBy(row => row.OfferingName),
			"stage" or "currentstage" => descending ? query.OrderByDescending(row => row.StageName) : query.OrderBy(row => row.StageName),
			"status" or "applicationstatus" => descending ? query.OrderByDescending(row => row.Status) : query.OrderBy(row => row.Status),
			"assignedstaff" => descending ? query.OrderByDescending(row => row.AssignedStaff) : query.OrderBy(row => row.AssignedStaff),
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
		["Application number"] = row.Number,
		["Applicant name"] = row.ApplicantName,
		["Class"] = row.ClassName,
		["Offering"] = row.OfferingName,
		["Current stage"] = row.StageName,
		["Application status"] = row.Status switch
		{
			AdmissionApplicationStatus.InReview => "In review",
			AdmissionApplicationStatus.OfferAccepted => "Offer accepted",
			AdmissionApplicationStatus.OfferDeclined => "Offer declined",
			AdmissionApplicationStatus.AdmissionFinalized => "Admission finalized",
			_ => row.Status.ToString()
		},
		["Assigned staff"] = string.IsNullOrWhiteSpace(row.AssignedStaff) ? null : row.AssignedStaff,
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
		public string? AssignedStaff { get; init; }
		public DateTime StartedAt { get; init; }
		public DateTime? SubmittedAt { get; init; }
		public bool IsRegistrationDraft { get; init; }
		public bool CanAwaitParent { get; init; }
		public bool WithParent { get; set; }
	}
}
