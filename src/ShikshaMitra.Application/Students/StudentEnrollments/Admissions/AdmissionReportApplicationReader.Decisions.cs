using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionReportApplicationReader
{
	private static readonly string[] DecisionColumns =
	[
		"Application number", "Applicant name", "Class", "Offering", "Decision", "Decision date", "Finalization",
		"Finalized date", "Student Setup", "Student activation", "Activated date"
	];

	private static readonly Expression<Func<AdmissionApplication, bool>> AwaitingFinalization = row =>
		!row.FinalizedAt.HasValue && (row.Status == AdmissionApplicationStatus.Approved ||
			row.Status == AdmissionApplicationStatus.Offered || row.Status == AdmissionApplicationStatus.OfferAccepted);

	public async Task<AdmissionReportPreviewDto> ReadDecisionsAsync(AdmissionReportInput input)
	{
		var applications = await GetApplicationsAsync(input);
		var pending = await PendingDecisionsAsync(applications);
		var awaitingFinalization = applications.Select(row => row.Application).Where(AwaitingFinalization);
		var recorded = await GetRecordedDecisionsAsync();
		var setupCases = await GetScopedOnboardingAsync(input.AcademicYearId);
		var activations = await GetActivationsAsync();
		var named = await WithApplicantAsync(applications);
		var query = from row in named
			let status = row.Application.Status
			let decision = status == AdmissionApplicationStatus.Waitlisted || status == AdmissionApplicationStatus.Rejected ||
				status == AdmissionApplicationStatus.Withdrawn ? status :
				status == AdmissionApplicationStatus.Approved || status == AdmissionApplicationStatus.Offered ||
				status == AdmissionApplicationStatus.OfferAccepted || status == AdmissionApplicationStatus.OfferDeclined ||
				status == AdmissionApplicationStatus.Enrolled || status == AdmissionApplicationStatus.AdmissionFinalized
					? AdmissionApplicationStatus.Approved : (AdmissionApplicationStatus?)null
			where decision.HasValue || pending.Any(item => item.Id == row.Application.Id)
			join setup in setupCases on new { ApplicationId = row.Application.Id, CaseId = row.Application.OnboardingCaseId }
				equals new { setup.ApplicationId, CaseId = (Guid?)setup.Id } into matchingCases
			from setup in matchingCases.DefaultIfEmpty()
			let activated = setup != null && setup.Status != StudentOnboardingStatus.Cancelled && setup.StudentEnrollmentId.HasValue ||
				status == AdmissionApplicationStatus.Enrolled && row.Application.StudentEnrollmentId.HasValue
			select new DecisionRow
			{
				Id = row.Application.Id,
				Number = row.Application.ApplicationNumber,
				ApplicantName = row.ApplicantName,
				ClassName = row.ClassName,
				OfferingName = row.OfferingName,
				Outcome = decision,
				DecisionAt = recorded.Where(item => item.ApplicationId == row.Application.Id && item.Status == decision)
					.Select(item => (DateTime?)item.OccurredAt).Max() ??
					(decision.HasValue && status == decision ? row.Application.DecisionAt : null),
				AwaitingFinalization = awaitingFinalization.Any(item => item.Id == row.Application.Id),
				Finalized = row.Application.FinalizedAt.HasValue || status == AdmissionApplicationStatus.AdmissionFinalized,
				FinalizedAt = row.Application.FinalizedAt,
				SetupId = (Guid?)setup.Id,
				SetupStatus = setup == null ? null : setup.Status,
				ActivationPending = setup != null && setup.Status != StudentOnboardingStatus.Cancelled && !activated,
				Activated = activated,
				ActivatedAt = setup == null || !activated ? null : activations.Where(item => item.OnboardingCaseId == setup.Id)
					.Select(item => (DateTime?)item.CreationTime).Min()
			};
		query = FilterDecisionRows(input, query);
		var (total, page) = await ReadPageAsync(SortDecisionRows(query, input.Sorting), input);
		return new AdmissionReportPreviewDto
		{
			Columns = [.. DecisionColumns],
			TotalCount = total,
			Rows = page.Select(MapDecisionRow).ToList(),
			SubjectIds = page.Select(row => row.Id).ToList(),
			RelatedSetupCaseIds = page.Where(row => row.SetupId.HasValue).Select(row => row.SetupId!.Value).ToList()
		};
	}

	private Task<IQueryable<AdmissionApplication>> PendingDecisionsAsync(IQueryable<ReportApplication> applications) =>
		_dashboard.ApplyAsync(applications.Select(row => row.Application)
			.Where(row => row.Status != AdmissionApplicationStatus.Waitlisted), false, true, null);

	private static IQueryable<DecisionRow> FilterDecisionRows(AdmissionReportInput input, IQueryable<DecisionRow> query)
	{
		query = input.DecisionStatus switch
		{
			"pending" => query.Where(row => row.Outcome == null),
			"approved" => query.Where(row => row.Outcome == AdmissionApplicationStatus.Approved),
			"waitlisted" => query.Where(row => row.Outcome == AdmissionApplicationStatus.Waitlisted),
			"rejected" => query.Where(row => row.Outcome == AdmissionApplicationStatus.Rejected),
			"withdrawn" => query.Where(row => row.Outcome == AdmissionApplicationStatus.Withdrawn),
			_ => query
		};
		query = input.FinalizationStatus switch
		{
			"pending" => query.Where(row => row.AwaitingFinalization),
			"finalized" => query.Where(row => row.Finalized),
			_ => query
		};
		query = input.ActivationStatus switch
		{
			"pending" => query.Where(row => row.ActivationPending),
			"activated" => query.Where(row => row.Activated),
			_ => query
		};
		if (input.Search is { } search)
		{
			search = search.ToLowerInvariant();
			query = query.Where(row => row.Number.ToLower().Contains(search) || row.ApplicantName.ToLower().Contains(search) ||
				row.ClassName != null && row.ClassName.ToLower().Contains(search) || row.OfferingName.ToLower().Contains(search));
		}
		var (start, end) = AdmissionReportCriteria.LocalWindow(input);
		if (input.DateBy == "finalized")
		{
			if (start.HasValue) query = query.Where(row => row.FinalizedAt >= start);
			if (end.HasValue) query = query.Where(row => row.FinalizedAt < end);
		}
		else
		{
			if (start.HasValue) query = query.Where(row => row.DecisionAt >= start);
			if (end.HasValue) query = query.Where(row => row.DecisionAt < end);
		}
		return query;
	}

	private static IOrderedQueryable<DecisionRow> SortDecisionRows(IQueryable<DecisionRow> query, string? sorting)
	{
		var (column, descending) = SortBy(sorting, "decisionat");
		var sorted = column switch
		{
			"applicationnumber" => descending ? query.OrderByDescending(row => row.Number) : query.OrderBy(row => row.Number),
			"applicantname" => descending ? query.OrderByDescending(row => row.ApplicantName) : query.OrderBy(row => row.ApplicantName),
			"class" or "standardname" => descending ? query.OrderByDescending(row => row.ClassName) : query.OrderBy(row => row.ClassName),
			"offering" => descending ? query.OrderByDescending(row => row.OfferingName) : query.OrderBy(row => row.OfferingName),
			"decision" => descending ? query.OrderByDescending(row => row.Outcome) : query.OrderBy(row => row.Outcome),
			"finalization" => descending ? query.OrderByDescending(row => row.Finalized ? 2 : row.AwaitingFinalization ? 1 : 0)
				: query.OrderBy(row => row.Finalized ? 2 : row.AwaitingFinalization ? 1 : 0),
			"studentsetup" => descending ? query.OrderByDescending(row => row.SetupStatus) : query.OrderBy(row => row.SetupStatus),
			"studentactivation" => descending ? query.OrderByDescending(row => row.Activated ? 1 : row.ActivationPending ? 2 : 0)
				: query.OrderBy(row => row.Activated ? 1 : row.ActivationPending ? 2 : 0),
			"finalizedat" or "finalizeddate" => descending ? query.OrderByDescending(row => row.FinalizedAt) : query.OrderBy(row => row.FinalizedAt),
			"activatedat" or "activateddate" => descending ? query.OrderByDescending(row => row.ActivatedAt) : query.OrderBy(row => row.ActivatedAt),
			"decisionat" or "decisiondate" when !descending => query.OrderByDescending(row => row.DecisionAt.HasValue).ThenBy(row => row.DecisionAt),
			_ => query.OrderByDescending(row => row.DecisionAt.HasValue).ThenByDescending(row => row.DecisionAt)
		};
		return sorted.ThenBy(row => row.Id);
	}

	private static Dictionary<string, string?> MapDecisionRow(DecisionRow row) => new()
	{
		["Application number"] = row.Number,
		["Applicant name"] = row.ApplicantName,
		["Class"] = row.ClassName,
		["Offering"] = row.OfferingName,
		["Decision"] = row.Outcome?.ToString() ?? "Pending decision",
		["Decision date"] = SchoolDate(row.DecisionAt),
		["Finalization"] = row.Finalized ? "Finalized" : row.AwaitingFinalization ? "Awaiting finalization" : null,
		["Finalized date"] = SchoolDate(row.FinalizedAt),
		["Student Setup"] = row.SetupStatus switch
		{
			StudentOnboardingStatus.InProgress => "In progress",
			StudentOnboardingStatus.NeedsAttention => "Needs attention",
			StudentOnboardingStatus.ReadyForActivation => "Ready for activation",
			_ => row.SetupStatus?.ToString()
		},
		["Student activation"] = row.Activated ? "Activated" : row.ActivationPending ? "Awaiting activation" : null,
		["Activated date"] = SchoolDate(row.ActivatedAt)
	};

	private sealed class DecisionRow
	{
		public Guid Id { get; init; }
		public string Number { get; init; } = "";
		public string ApplicantName { get; init; } = "";
		public string? ClassName { get; init; }
		public string OfferingName { get; init; } = "";
		public AdmissionApplicationStatus? Outcome { get; init; }
		public DateTime? DecisionAt { get; init; }
		public bool AwaitingFinalization { get; init; }
		public bool Finalized { get; init; }
		public DateTime? FinalizedAt { get; init; }
		public Guid? SetupId { get; init; }
		public StudentOnboardingStatus? SetupStatus { get; init; }
		public bool ActivationPending { get; init; }
		public bool Activated { get; init; }
		public DateTime? ActivatedAt { get; init; }
	}
}
