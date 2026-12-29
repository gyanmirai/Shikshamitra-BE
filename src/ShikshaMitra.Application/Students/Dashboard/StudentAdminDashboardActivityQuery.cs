using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Dashboard;

/// <summary>One shared scoped event projection for dashboard totals, time buckets and supporting record lists.</summary>
[RemoteService(false)]
public class StudentAdminDashboardActivityQuery(
	AdmissionInquiryScopeAccessService inquiryScope,
	AdmissionApplicationScopeAccessService applicationScope,
	AdmissionApplicationWorkspaceQueryService workspace,
	IUserScopeAccessService userScopes,
	IRepository<AdmissionCycle, Guid> cycles,
	IRepository<AdmissionOffering, Guid> offerings,
	IRepository<AdmissionApplicant, Guid> applicants,
	IRepository<AdmissionApplication, Guid> applications,
	IRepository<AdmissionFormSubmission, Guid> submissions,
	IRepository<StudentOnboardingCase, Guid> onboarding,
	IStudentRepository students,
	IRepository<Standard, Guid> standards,
	IRepository<Division, Guid> divisions) : ApplicationService
{
	internal static readonly string[] KnownMilestones = ["newInquiries", "applicationsSubmitted", "admissionsFinalized", "setupCompleted"];

	internal async Task<Dictionary<string, IQueryable<ActivityEvent>>> MilestonesAsync(StudentModuleDashboardFilter filter,
		StudentModuleDashboardContextDto context, string? metric = null, string? module = null)
	{
		var result = new Dictionary<string, IQueryable<ActivityEvent>>(StringComparer.Ordinal);
		if (module != "onboarding" && context.Links.Any(link => link.Id == "inquiries") && (metric == null || metric == "newInquiries"))
			result.Add("newInquiries", await InquiryEventsAsync(await InquiriesAsync(filter), "newInquiries"));
		if (module != "onboarding" && context.Links.Any(link => link.Id == "applications") && (metric == null || metric is "applicationsSubmitted" or "admissionsFinalized"))
		{
			var rows = await ApplicationEventsAsync(filter);
			if (metric == null || metric == "applicationsSubmitted")
			{
				result.Add("applicationsSubmitted", rows.Where(row => row.FirstSubmittedAt.HasValue).Select(row => new ActivityEvent
				{
					Id = row.Id, Metric = "applicationsSubmitted", Name = row.Name, Reference = row.Reference,
					ClassName = row.ClassName, DivisionName = row.DivisionName, OccurredAt = row.FirstSubmittedAt!.Value,
					DecisionWorkspace = row.DecisionWorkspace
				}));
			}
			if (metric == null || metric == "admissionsFinalized")
			{
				result.Add("admissionsFinalized", rows.Where(row => row.FinalizedAt.HasValue).Select(row => new ActivityEvent
				{
					Id = row.Id, Metric = "admissionsFinalized", Name = row.Name, Reference = row.Reference,
					ClassName = row.ClassName, DivisionName = row.DivisionName, OccurredAt = row.FinalizedAt!.Value,
					DecisionWorkspace = true
				}));
			}
		}
		if (module != "admissions" && context.Links.Any(link => link.Id == "onboarding") && (metric == null || metric == "setupCompleted"))
			result.Add("setupCompleted", await CompletedSetupEventsAsync(filter));
		return result;
	}

	internal async Task<IQueryable<AdmissionOffering>> OfferingsAsync(StudentModuleDashboardFilter filter)
	{
		var tenantId = CurrentTenant.Id;
		var selectedCycles = (await cycles.GetQueryableAsync()).Where(row => row.TenantId == tenantId && row.AcademicYearId == filter.YearId);
		var query = (await offerings.GetQueryableAsync()).Where(row => row.TenantId == tenantId &&
			selectedCycles.Any(cycle => cycle.Id == row.AdmissionCycleId) &&
			(!filter.BoardId.HasValue || row.BoardId == filter.BoardId) &&
			(!filter.MediumId.HasValue || row.MediumId == filter.MediumId) &&
			(!filter.StandardId.HasValue || row.StandardId == filter.StandardId));
		return query;
	}

	internal async Task<IQueryable<AdmissionOffering>> WorkflowOfferingsAsync(StudentModuleDashboardFilter filter)
	{
		var configured = await OfferingsAsync(filter);
		var allowed = await applicationScope.GetScopedOfferingsAsync();
		configured = configured.Where(row => allowed.Any(offering => offering.Id == row.Id));
		if (filter.DivisionId.HasValue)
		{
			var divisionRows = await divisions.GetQueryableAsync();
			configured = configured.Where(row => divisionRows.Any(division => division.TenantId == CurrentTenant.Id &&
				division.Id == filter.DivisionId && division.StandardId == row.StandardId));
		}
		return configured;
	}

	private async Task<IQueryable<StudentOnboardingCase>> SetupAsync(StudentModuleDashboardFilter filter)
	{
		var tenantId = CurrentTenant.Id;
		return StudentOnboardingAppService.ApplyCaseScope((await onboarding.GetQueryableAsync())
			.Where(row => row.TenantId == tenantId), await userScopes.GetCurrentUserScopeAsync())
			.Where(row => row.AcademicYearId == filter.YearId &&
				(!filter.BoardId.HasValue || row.IntendedBoardId == filter.BoardId) &&
				(!filter.MediumId.HasValue || row.IntendedMediumId == filter.MediumId) &&
				(!filter.StandardId.HasValue || row.IntendedStandardId == filter.StandardId) &&
				(!filter.DivisionId.HasValue || row.DivisionId == filter.DivisionId));
	}

	private async Task<IQueryable<AdmissionApplication>> ApplicationsAsync(StudentModuleDashboardFilter filter)
	{
		var tenantId = CurrentTenant.Id;
		var query = (await applicationScope.GetScopedApplicationsAsync()).Where(row => row.TenantId == tenantId);
		var allowedOfferings = await OfferingsAsync(filter);
		query = query.Where(row => allowedOfferings.Any(offering => offering.Id == row.AdmissionOfferingId && offering.AdmissionCycleId == row.AdmissionCycleId));
		if (filter.DivisionId.HasValue)
		{
			var cases = await SetupAsync(filter);
			query = query.Where(row => cases.Any(item => item.ApplicationId == row.Id));
		}
		return query;
	}

	private async Task<IQueryable<AdmissionInquiry>> InquiriesAsync(StudentModuleDashboardFilter filter)
	{
		var tenantId = CurrentTenant.Id;
		var selectedCycles = (await cycles.GetQueryableAsync()).Where(row => row.TenantId == tenantId && row.AcademicYearId == filter.YearId);
		var query = (await inquiryScope.GetScopedQueryAsync()).Where(row => row.TenantId == tenantId &&
			selectedCycles.Any(cycle => cycle.Id == row.AdmissionCycleId));
		if (filter.BoardId.HasValue || filter.MediumId.HasValue || filter.StandardId.HasValue)
		{
			var allowedOfferings = await OfferingsAsync(filter);
			query = query.Where(row => allowedOfferings.Any(offering => offering.Id == row.AdmissionOfferingId));
		}
		if (filter.DivisionId.HasValue)
		{
			var caseApplications = await ApplicationsAsync(filter);
			query = query.Where(row => caseApplications.Any(item => item.InquiryId == row.Id));
		}
		return query;
	}

	internal async Task<IQueryable<InquiryCohortRow>> CohortAsync(StudentModuleDashboardFilter filter, DateTime start, DateTime end,
		DateTime asOf)
	{
		var inquiryRows = (await InquiriesAsync(filter)).Where(row => row.CreationTime >= start && row.CreationTime < end &&
			row.CreationTime <= asOf);
		var applicationRows = await ApplicationsAsync(filter);
		var tenantId = CurrentTenant.Id;
		var firstSubmissions = (await submissions.GetQueryableAsync()).Where(row => row.TenantId == tenantId);
		return inquiryRows.Select(inquiry => new InquiryCohortRow
		{
			Inquiry = inquiry,
			Submitted = applicationRows.Any(row => row.InquiryId == inquiry.Id &&
				(firstSubmissions.Where(s => s.ApplicationId == row.Id).Select(s => (DateTime?)s.SubmittedAt).Min() ?? row.SubmittedAt) <= asOf),
			Finalized = applicationRows.Any(row => row.InquiryId == inquiry.Id && row.FinalizedAt.HasValue && row.FinalizedAt <= asOf &&
				(firstSubmissions.Where(s => s.ApplicationId == row.Id).Select(s => (DateTime?)s.SubmittedAt).Min() ?? row.SubmittedAt) <= asOf)
		});
	}

	internal async Task<IQueryable<ActivityEvent>> InquiryEventsAsync(IQueryable<AdmissionInquiry> inquiryRows, string metric)
	{
		var tenantId = CurrentTenant.Id;
		var offeringRows = (await offerings.GetQueryableAsync()).Where(item => item.TenantId == tenantId);
		var classRows = (await standards.GetQueryableAsync()).Where(item => item.TenantId == tenantId);
		return from inquiry in inquiryRows
			join offering in offeringRows on inquiry.AdmissionOfferingId equals (Guid?)offering.Id into matchedOfferings
			from offering in matchedOfferings.DefaultIfEmpty()
			join standard in classRows on offering.StandardId equals standard.Id into matchedClasses
			from standard in matchedClasses.DefaultIfEmpty()
			select new ActivityEvent
			{
				Id = inquiry.Id, Metric = metric, Name = inquiry.ApplicantName, Reference = inquiry.InquiryNumber,
				ClassName = standard == null ? null : standard.Name, DivisionName = null,
				OccurredAt = inquiry.CreationTime, DecisionWorkspace = false
			};
	}

	private async Task<IQueryable<ApplicationActivityRow>> ApplicationEventsAsync(StudentModuleDashboardFilter filter)
	{
		var tenantId = CurrentTenant.Id;
		var rows = await workspace.ProjectAsync(await ApplicationsAsync(filter));
		var applicantRows = (await applicants.GetQueryableAsync()).Where(item => item.TenantId == tenantId);
		var inquiryRows = await inquiryScope.GetScopedQueryAsync();
		var offeringRows = await OfferingsAsync(filter);
		var classRows = (await standards.GetQueryableAsync()).Where(item => item.TenantId == tenantId);
		var caseRows = await SetupAsync(filter);
		var divisionRows = (await divisions.GetQueryableAsync()).Where(item => item.TenantId == tenantId);
		var firstSubmissions = (await submissions.GetQueryableAsync()).Where(item => item.TenantId == tenantId);
		return from row in rows
			join offering in offeringRows on row.Application.AdmissionOfferingId equals offering.Id
			join applicant in applicantRows on row.Application.ApplicantId equals applicant.Id into matchedApplicants
			from applicant in matchedApplicants.DefaultIfEmpty()
			join inquiry in inquiryRows on row.Application.InquiryId equals (Guid?)inquiry.Id into matchedInquiries
			from inquiry in matchedInquiries.DefaultIfEmpty()
			join standard in classRows on offering.StandardId equals standard.Id into matchedClasses
			from standard in matchedClasses.DefaultIfEmpty()
			select new ApplicationActivityRow
			{
				Id = row.Application.Id,
				Name = applicant == null ? (inquiry == null ? "" : inquiry.ApplicantName) : (applicant.FirstName + " " + (applicant.LastName ?? "")).Trim(),
				Reference = row.Application.ApplicationNumber, ClassName = standard == null ? null : standard.Name,
				DivisionName = (from setup in caseRows
					join division in divisionRows on setup.DivisionId equals (Guid?)division.Id
					where setup.Id == row.Application.OnboardingCaseId && setup.ApplicationId == row.Application.Id
					select division.Name).FirstOrDefault(),
				// Use the canonical Admissions Overview first recorded staff submission date.
				FirstSubmittedAt = firstSubmissions.Where(s => s.ApplicationId == row.Application.Id)
					.Select(s => (DateTime?)s.SubmittedAt).Min() ?? row.Application.SubmittedAt,
				FinalizedAt = row.Application.FinalizedAt, DecisionWorkspace = row.HasReachedDecision ||
					row.Application.Status == AdmissionApplicationStatus.Withdrawn
			};
	}

	private async Task<IQueryable<ActivityEvent>> CompletedSetupEventsAsync(StudentModuleDashboardFilter filter)
	{
		var tenantId = CurrentTenant.Id;
		var setupRows = (await SetupAsync(filter)).Where(row => row.Status == StudentOnboardingStatus.Completed && row.CompletedAt.HasValue);
		var applicationRows = (await applications.GetQueryableAsync()).Where(row => row.TenantId == tenantId);
		var studentRows = (await students.GetQueryableWithoutAutoIncludesAsync()).Where(row => row.TenantId == tenantId);
		var classRows = (await standards.GetQueryableAsync()).Where(row => row.TenantId == tenantId);
		var divisionRows = (await divisions.GetQueryableAsync()).Where(row => row.TenantId == tenantId);
		return from setup in setupRows
			join application in applicationRows on setup.ApplicationId equals application.Id
			join student in studentRows on setup.StudentId equals student.Id
			join standard in classRows on setup.IntendedStandardId equals standard.Id into matchedClasses
			from standard in matchedClasses.DefaultIfEmpty()
			join division in divisionRows on setup.DivisionId equals (Guid?)division.Id into matchedDivisions
			from division in matchedDivisions.DefaultIfEmpty()
			select new ActivityEvent
			{
				Id = setup.Id, Metric = "setupCompleted", Name = ((student.FirstName ?? "") + " " + (student.LastName ?? "")).Trim(),
				Reference = application.ApplicationNumber, ClassName = standard == null ? null : standard.Name,
				DivisionName = division == null ? null : division.Name, OccurredAt = setup.CompletedAt!.Value,
				DecisionWorkspace = false
			};
	}

	private sealed class ApplicationActivityRow
	{
		public Guid Id { get; init; }
		public string Name { get; init; } = "";
		public string Reference { get; init; } = "";
		public string? ClassName { get; init; }
		public string? DivisionName { get; init; }
		public DateTime? FirstSubmittedAt { get; init; }
		public DateTime? FinalizedAt { get; init; }
		public bool DecisionWorkspace { get; init; }
	}
}

internal sealed class ActivityEvent
{
	public Guid Id { get; init; }
	public string Metric { get; init; } = "";
	public string Name { get; init; } = "";
	public string Reference { get; init; } = "";
	public string? ClassName { get; init; }
	public string? DivisionName { get; init; }
	public DateTime OccurredAt { get; init; }
	public bool DecisionWorkspace { get; init; }
}

internal sealed class InquiryCohortRow
{
	public AdmissionInquiry Inquiry { get; init; } = null!;
	public bool Submitted { get; init; }
	public bool Finalized { get; init; }
}
