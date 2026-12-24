using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionReportApplicationReader
{
	private static readonly string[] DecisionColumns =
	[
		AdmissionReportColumns.StudentNumber, AdmissionReportColumns.Student, "Class", "Decision",
		"Days Waiting", "Decision By", "Finalized By"
	];

	private static readonly string[] LegacyDecisionColumns =
	[
		AdmissionReportColumns.StudentNumber, AdmissionReportColumns.Student, "Class", "Offering", "Decision", "Decision date", "Finalization",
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
		var tenantId = CurrentTenant.Id;
		var users = (await _users.GetQueryableAsync()).Where(item => item.TenantId == tenantId);
		var finalizedHistory = (await _decisionHistory.GetQueryableAsync()).Where(item =>
			item.TenantId == tenantId && item.Status == AdmissionApplicationStatus.AdmissionFinalized && item.Action == null);
		var currentStages = (await _stages.GetQueryableAsync()).Where(item =>
			item.TenantId == tenantId && item.StageType == AdmissionWorkflowStageType.Approval &&
			item.Status == AdmissionRuntimeStageStatus.Active);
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
			let awaitingFinalizationNow = awaitingFinalization.Any(item => item.Id == row.Application.Id)
			let finalized = row.Application.FinalizedAt.HasValue || status == AdmissionApplicationStatus.AdmissionFinalized
			let activationPending = setup != null && setup.Status != StudentOnboardingStatus.Cancelled && !activated
			let decisionAt = recorded.Where(item => item.ApplicationId == row.Application.Id && item.Status == decision)
				.Select(item => (DateTime?)item.OccurredAt).Max() ?? (decision.HasValue && status == decision ? row.Application.DecisionAt : null)
			let decisionActor = recorded.Where(item => item.ApplicationId == row.Application.Id && item.Status == decision)
				.OrderByDescending(item => item.OccurredAt).ThenByDescending(item => item.Id).Select(item => item.ActorId).FirstOrDefault()
			let finalizationActor = finalizedHistory.Where(item => item.ApplicationId == row.Application.Id)
				.OrderByDescending(item => item.OccurredAt).ThenByDescending(item => item.Id).Select(item => item.ActorId).FirstOrDefault()
			select new DecisionRow
			{
				Id = row.Application.Id,
				Number = row.Application.ApplicationNumber,
				ApplicantName = row.ApplicantName,
				ClassName = row.ClassName,
				OfferingName = row.OfferingName,
				Outcome = decision,
				DecisionAt = decisionAt,
				AwaitingFinalization = awaitingFinalizationNow,
				Finalized = finalized,
				FinalizedAt = row.Application.FinalizedAt,
				SetupId = (Guid?)setup.Id,
				SetupStatus = setup == null ? null : setup.Status,
				ActivationPending = activationPending,
				Activated = activated,
				WaitingSince = decision == null
					? currentStages.Where(item => item.Id == row.Application.CurrentStageInstanceId)
						.Select(item => item.EnteredAt).FirstOrDefault()
					: awaitingFinalizationNow ? decisionAt
					: finalized && activationPending ? row.Application.FinalizedAt : null,
				DecisionBy = decisionActor.HasValue ? users.Where(item => item.Id == decisionActor)
					.Select(item => ((item.Name ?? "") + " " + (item.Surname ?? "")).Trim()).FirstOrDefault() : null,
				FinalizedBy = finalized && finalizationActor.HasValue ? users.Where(item => item.Id == finalizationActor)
					.Select(item => ((item.Name ?? "") + " " + (item.Surname ?? "")).Trim()).FirstOrDefault() : null,
				ActivatedAt = setup == null || !activated ? null : activations.Where(item => item.OnboardingCaseId == setup.Id)
					.Select(item => (DateTime?)item.CreationTime).Min()
			};
		query = FilterDecisionRows(input, query);
		var usesDecisionLayout = input.DecisionFilters != null;
		var queues = usesDecisionLayout && input.MaxResultCount <= 100
			? await AsyncExecuter.FirstOrDefaultAsync(query.GroupBy(_ => 1).Select(group => new AdmissionDecisionReportQueueCounts(
				group.Count(row => row.Outcome == null), group.Count(row => row.AwaitingFinalization),
				group.Count(row => row.Finalized && row.ActivationPending)))) ?? new(0, 0, 0)
			: null;
		query = input.DecisionFilters?.Queue switch
		{
			"decision" => query.Where(row => row.Outcome == null),
			"finalization" => query.Where(row => row.AwaitingFinalization),
			"activation" => query.Where(row => row.Finalized && row.ActivationPending),
			_ => query
		};
		var (total, page) = await ReadPageAsync(SortDecisionRows(query, input.Sorting), input);
		var today = AdmissionReportCriteria.LocalDate(Clock.Now.ToUniversalTime());
		return new AdmissionReportPreviewDto
		{
			Columns = [.. (usesDecisionLayout ? DecisionColumns : LegacyDecisionColumns)],
			TotalCount = total,
			Rows = usesDecisionLayout ? page.Select(row => MapDecisionRow(row, today)).ToList() : page.Select(MapLegacyDecisionRow).ToList(),
			DecisionQueues = queues,
			SubjectIds = page.Select(row => row.Id).ToList(),
			RelatedSetupCaseIds = page.Where(row => row.SetupId.HasValue).Select(row => row.SetupId!.Value).ToList()
		};
	}

	private Task<IQueryable<AdmissionApplication>> PendingDecisionsAsync(IQueryable<ReportApplication> applications) =>
		_dashboard.ApplyAsync(applications.Select(row => row.Application)
			.Where(row => row.Status != AdmissionApplicationStatus.Waitlisted), false, true, null);

	private static IQueryable<DecisionRow> FilterDecisionRows(AdmissionReportInput input, IQueryable<DecisionRow> query)
	{
		var filters = input.DecisionFilters;
		var outcomes = SelectedDecisionValues(filters?.Outcomes, input.DecisionStatus);
		if (outcomes.Length > 0)
		{
			var includePending = outcomes.Contains("pending");
			var recorded = outcomes.Where(value => value != "pending")
				.Select(value => Enum.Parse<AdmissionApplicationStatus>(value, ignoreCase: true)).ToArray();
			query = query.Where(row => row.Outcome.HasValue ? Enumerable.Contains(recorded, row.Outcome.Value) : includePending);
		}
		var finalization = SelectedDecisionValues(filters?.FinalizationStatuses, input.FinalizationStatus);
		if (finalization.Length > 0)
		{
			var awaiting = finalization.Contains("pending");
			var finalized = finalization.Contains("finalized");
			query = query.Where(row => awaiting && row.AwaitingFinalization || finalized && row.Finalized);
		}
		var activation = SelectedDecisionValues(filters?.ActivationStatuses, input.ActivationStatus);
		if (activation.Length > 0)
		{
			var awaiting = activation.Contains("pending");
			var activated = activation.Contains("activated");
			query = query.Where(row => awaiting && row.ActivationPending || activated && row.Activated);
		}
		if (input.Search is { } search)
		{
			search = search.ToLowerInvariant();
			query = query.Where(row => row.Number.ToLower().Contains(search) || row.ApplicantName.ToLower().Contains(search) ||
				row.ClassName != null && row.ClassName.ToLower().Contains(search) || row.OfferingName.ToLower().Contains(search));
		}
		var (start, end) = AdmissionReportCriteria.LocalWindow(input);
		if (start.HasValue || end.HasValue)
		{
			var dateFields = filters?.DateFields ?? [input.DateBy ?? "decision"];
			var byDecision = dateFields.Length == 0 || dateFields.Contains("decision");
			var byFinalization = dateFields.Length == 0 || dateFields.Contains("finalized");
			query = query.Where(row =>
				byDecision && row.DecisionAt.HasValue && (!start.HasValue || row.DecisionAt >= start) &&
				(!end.HasValue || row.DecisionAt < end) ||
				byFinalization && row.FinalizedAt.HasValue && (!start.HasValue || row.FinalizedAt >= start) &&
				(!end.HasValue || row.FinalizedAt < end));
		}
		return query;
	}

	private static string[] SelectedDecisionValues(string[]? values, string? legacy) =>
		values ?? (legacy == null ? [] : [legacy]);

	private static IOrderedQueryable<DecisionRow> SortDecisionRows(IQueryable<DecisionRow> query, string? sorting)
	{
		var (column, descending) = SortBy(sorting, "decisionat");
		var sorted = column switch
		{
			"studentnumber" or "applicationnumber" => descending ? query.OrderByDescending(row => row.Number) : query.OrderBy(row => row.Number),
			"student" or "applicantname" => descending ? query.OrderByDescending(row => row.ApplicantName) : query.OrderBy(row => row.ApplicantName),
			"class" or "standardname" => descending ? query.OrderByDescending(row => row.ClassName) : query.OrderBy(row => row.ClassName),
			"offering" => descending ? query.OrderByDescending(row => row.OfferingName) : query.OrderBy(row => row.OfferingName),
			"decision" => descending ? query.OrderByDescending(row => row.Outcome) : query.OrderBy(row => row.Outcome),
			"dayswaiting" => descending
				? query.OrderByDescending(row => row.WaitingSince.HasValue).ThenBy(row => row.WaitingSince)
				: query.OrderByDescending(row => row.WaitingSince.HasValue).ThenByDescending(row => row.WaitingSince),
			"decisionby" => descending ? query.OrderByDescending(row => row.DecisionBy) : query.OrderBy(row => row.DecisionBy),
			"finalizedby" => descending ? query.OrderByDescending(row => row.FinalizedBy) : query.OrderBy(row => row.FinalizedBy),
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

	private static Dictionary<string, string?> MapDecisionRow(DecisionRow row, DateOnly today) => new()
	{
		[AdmissionReportColumns.StudentNumber] = row.Number,
		[AdmissionReportColumns.Student] = row.ApplicantName,
		["Class"] = row.ClassName,
		["Decision"] = row.Outcome?.ToString() ?? "Pending",
		["Days Waiting"] = row.WaitingSince is { } waitedSince
			? Math.Max(0, today.DayNumber - AdmissionReportCriteria.LocalDate(waitedSince).DayNumber).ToString(CultureInfo.InvariantCulture)
			: null,
		["Decision By"] = string.IsNullOrWhiteSpace(row.DecisionBy) ? null : row.DecisionBy,
		["Finalized By"] = string.IsNullOrWhiteSpace(row.FinalizedBy) ? null : row.FinalizedBy
	};

	private static Dictionary<string, string?> MapLegacyDecisionRow(DecisionRow row) => new()
	{
		[AdmissionReportColumns.StudentNumber] = row.Number,
		[AdmissionReportColumns.Student] = row.ApplicantName,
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
		public DateTime? WaitingSince { get; init; }
		public string? DecisionBy { get; init; }
		public string? FinalizedBy { get; init; }
	}
}
