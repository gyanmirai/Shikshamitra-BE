using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[RemoteService(false)]
public partial class AdmissionReportApplicationReader(
	AdmissionApplicationScopeAccessService applicationScope,
	AdmissionInquiryScopeAccessService inquiryScope,
	AdmissionDashboardQueryService dashboard,
	IUserScopeAccessService userScope,
	IRepository<AdmissionCycle, Guid> cycles,
	IRepository<AdmissionOffering, Guid> offerings,
	IRepository<Standard, Guid> standards,
	IRepository<AdmissionApplicant, Guid> applicants,
	IRepository<IdentityUser, Guid> users,
	IRepository<AdmissionActivity, Guid> activities,
	IRepository<AdmissionApplicationStageInstance, Guid> stages,
	IRepository<AdmissionApplicationWorkflowInstance, Guid> workflows,
	AdmissionParentRegistrationAccess parentAccess,
	IRepository<AdmissionApplicationDecisionHistory, Guid> decisions,
	IRepository<AdmissionFormSubmission, Guid> submissions,
	IRepository<StudentOnboardingCase, Guid> onboardingCases,
	IRepository<StudentOnboardingEvent, Guid> onboardingEvents) : ApplicationService, ITransientDependency
{
	private readonly AdmissionInquiryScopeAccessService _inquiryScope = inquiryScope;
	private readonly AdmissionDashboardQueryService _dashboard = dashboard;
	private readonly IRepository<IdentityUser, Guid> _users = users;
	private readonly IRepository<AdmissionActivity, Guid> _activities = activities;
	private readonly IRepository<AdmissionApplicationStageInstance, Guid> _stages = stages;
	private readonly IRepository<AdmissionApplicationWorkflowInstance, Guid> _workflows = workflows;
	private readonly AdmissionParentRegistrationAccess _parentAccess = parentAccess;
	private readonly IRepository<AdmissionApplicationDecisionHistory, Guid> _decisionHistory = decisions;

	private async Task<IQueryable<ReportApplication>> GetApplicationsAsync(AdmissionReportInput input)
	{
		var applications = await applicationScope.GetScopedApplicationsAsync();
		var filteredCycles = await GetCyclesAsync(input);
		var filteredOfferings = FilterOfferings(await GetTenantOfferingsAsync(), input);
		var tenantStandards = await GetStandardsAsync();
		var tenantId = CurrentTenant.Id;
		var tenantSubmissions = (await submissions.GetQueryableAsync()).Where(row => row.TenantId == tenantId);
		return from application in applications
			join cycle in filteredCycles on application.AdmissionCycleId equals cycle.Id
			join offering in filteredOfferings on application.AdmissionOfferingId equals offering.Id
			join standard in tenantStandards on offering.StandardId equals standard.Id into classes
			from standard in classes.DefaultIfEmpty()
			where offering.AdmissionCycleId == cycle.Id
			select new ReportApplication
			{
				Application = application,
				StandardId = offering.StandardId,
				ClassName = standard == null ? null : standard.Name,
				OfferingName = offering.Name == "" ? offering.Code : offering.Name,
				Track = offering.Track,
				// Keep the first staff submission date even when the form is reopened and submitted again.
				FirstSubmittedAt = tenantSubmissions.Where(row => row.ApplicationId == application.Id)
					.Select(row => (DateTime?)row.SubmittedAt).Min() ?? application.SubmittedAt
			};
	}

	private async Task<IQueryable<NamedApplication>> WithApplicantAsync(IQueryable<ReportApplication> applications)
	{
		var tenantId = CurrentTenant.Id;
		var tenantApplicants = (await applicants.GetQueryableAsync()).Where(row => row.TenantId == tenantId);
		return from row in applications
			join applicant in tenantApplicants on row.Application.ApplicantId equals applicant.Id into people
			from applicant in people.DefaultIfEmpty()
			select new NamedApplication
			{
				Application = row.Application,
				ClassName = row.ClassName,
				OfferingName = row.OfferingName,
				FirstSubmittedAt = row.FirstSubmittedAt,
				ApplicantName = applicant == null ? "" : (applicant.FirstName + " " + (applicant.LastName ?? "")).Trim()
			};
	}

	private async Task<IQueryable<AdmissionCycle>> GetCyclesAsync(AdmissionReportInput input)
	{
		var tenantId = CurrentTenant.Id;
		var scope = (AdmissionReportScopeFilters?)input.ApplicationFilters ?? (AdmissionReportScopeFilters?)input.DecisionFilters ?? input.OverviewFilters;
		var cycleIds = AdmissionReportCriteria.Selected(scope?.CycleIds, input.CycleId);
		return (await cycles.GetQueryableAsync()).Where(row => row.TenantId == tenantId &&
			row.AcademicYearId == input.AcademicYearId && (cycleIds.Length == 0 || Enumerable.Contains(cycleIds, row.Id)));
	}

	private async Task<IQueryable<AdmissionOffering>> GetTenantOfferingsAsync()
	{
		var tenantId = CurrentTenant.Id;
		return (await offerings.GetQueryableAsync()).Where(row => row.TenantId == tenantId);
	}

	private async Task<IQueryable<Standard>> GetStandardsAsync()
	{
		var tenantId = CurrentTenant.Id;
		return (await standards.GetQueryableAsync()).Where(row => row.TenantId == tenantId);
	}

	private static IQueryable<AdmissionOffering> FilterOfferings(IQueryable<AdmissionOffering> query, AdmissionReportInput input)
	{
		var filters = (AdmissionReportScopeFilters?)input.ApplicationFilters ?? (AdmissionReportScopeFilters?)input.DecisionFilters ?? input.OverviewFilters;
		var offeringIds = AdmissionReportCriteria.Selected(filters?.OfferingIds, input.OfferingId);
		var boardIds = AdmissionReportCriteria.Selected(filters?.BoardIds, input.BoardId);
		var mediumIds = AdmissionReportCriteria.Selected(filters?.MediumIds, input.MediumId);
		var standardIds = AdmissionReportCriteria.Selected(filters?.StandardIds, input.StandardId);
		var tracks = AdmissionReportCriteria.Selected(filters?.Tracks, input.Track);
		return query.Where(row => (offeringIds.Length == 0 || Enumerable.Contains(offeringIds, row.Id)) &&
			(boardIds.Length == 0 || Enumerable.Contains(boardIds, row.BoardId)) &&
			(mediumIds.Length == 0 || Enumerable.Contains(mediumIds, row.MediumId)) &&
			(standardIds.Length == 0 || Enumerable.Contains(standardIds, row.StandardId)) &&
			(tracks.Length == 0 || Enumerable.Contains(tracks, (int)row.Track)));
	}

	private async Task<IQueryable<StudentOnboardingCase>> GetScopedOnboardingAsync(Guid academicYearId)
	{
		var tenantId = CurrentTenant.Id;
		var scope = await userScope.GetCurrentUserScopeAsync();
		return StudentOnboardingAppService.ApplyCaseScope((await onboardingCases.GetQueryableAsync())
			.Where(row => row.TenantId == tenantId && row.AcademicYearId == academicYearId), scope);
	}

	private async Task<IQueryable<AdmissionApplicationDecisionHistory>> GetRecordedDecisionsAsync()
	{
		var tenantId = CurrentTenant.Id;
		// Offer/seat operations and journey resumption can repeat a status without recording a decision.
		return (await decisions.GetQueryableAsync()).Where(row => row.TenantId == tenantId &&
			(row.Action == null || row.Action == "journey-ended") &&
			(row.Status == AdmissionApplicationStatus.Approved || row.Status == AdmissionApplicationStatus.Waitlisted ||
				row.Status == AdmissionApplicationStatus.Rejected || row.Status == AdmissionApplicationStatus.Withdrawn));
	}

	private async Task<IQueryable<StudentOnboardingEvent>> GetActivationsAsync()
	{
		var tenantId = CurrentTenant.Id;
		return (await onboardingEvents.GetQueryableAsync()).Where(row => row.TenantId == tenantId && row.EventType == "Activated");
	}

	private async Task<(int Total, List<T> Rows)> ReadPageAsync<T>(IQueryable<T> query, AdmissionReportInput input)
	{
		var total = await AsyncExecuter.CountAsync(query);
		var rows = input.MaxResultCount == 100000 && total > input.MaxResultCount
			? []
			: await AsyncExecuter.ToListAsync(query.Skip(input.SkipCount).Take(input.MaxResultCount));
		return (total, rows);
	}

	private static (string Column, bool Descending) SortBy(string? sorting, string defaultColumn)
	{
		if (string.IsNullOrWhiteSpace(sorting)) return (defaultColumn, true);
		var field = sorting.Trim();
		var descending = field.EndsWith(" desc", StringComparison.OrdinalIgnoreCase);
		if (descending) field = field[..^5];
		else if (field.EndsWith(" asc", StringComparison.OrdinalIgnoreCase)) field = field[..^4];
		return (SortKey(field), descending);
	}

	private static string SortKey(string field) => field.Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();

	private static string? SchoolDate(DateTime? timestamp) => timestamp.HasValue
		? AdmissionReportCriteria.LocalDate(timestamp.Value).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
		: null;

	private sealed class ReportApplication
	{
		public AdmissionApplication Application { get; init; } = null!;
		public Guid StandardId { get; init; }
		public string? ClassName { get; init; }
		public string OfferingName { get; init; } = "";
		public AdmissionTrack Track { get; init; }
		public DateTime? FirstSubmittedAt { get; init; }
	}

	private sealed class NamedApplication
	{
		public AdmissionApplication Application { get; init; } = null!;
		public string? ClassName { get; init; }
		public string OfferingName { get; init; } = "";
		public string ApplicantName { get; init; } = "";
		public DateTime? FirstSubmittedAt { get; init; }
	}
}
