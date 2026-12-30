using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

[RemoteService(false)]
[Authorize(P.Dashboard.View)]
[Authorize(ShikshaMitraModulePermissions.Students)]
[Authorize(ShikshaMitraSubModulePermissions.StudentDashboard)]
public class StudentAdminDashboardActivityAppService(StudentDashboardAccess dashboard,
	StudentAdminDashboardActivityQuery queries)
	: ApplicationService, IStudentAdminDashboardActivityAppService
{
	public Task<StudentAdminDashboardActivityDto> GetAsync(StudentAdminDashboardActivityInput input) => ReadAsync(input, false);
	public Task<StudentAdminDashboardActivityDto> GetStaffAsync(StudentAdminDashboardActivityInput input) => ReadAsync(input, true);

	private async Task<StudentAdminDashboardActivityDto> ReadAsync(StudentAdminDashboardActivityInput input, bool staff)
	{
		using var read = StudentProfileReadContext.BeginActorRead(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id);
		var request = await AuthorizeAsync(input, staff);
		var sources = await queries.MilestonesAsync(request.Filter, request.Context, module: input.Module);
		var totals = new List<StudentAdminDashboardActivityMetricDto>();
		var buckets = Periods(request.From, request.To, request.GroupBy);
		var periodGroups = buckets.ToDictionary(item => item.From, _ => new List<StudentAdminDashboardActivityMetricDto>());
		var counts = new Dictionary<(string Metric, DateOnly Period), int>();
		var recent = new List<ActivityEvent>();
		if (sources.Count > 0)
		{
			var events = MergeEvents(sources.Values, request);
			counts = await GroupAsync(events, request);
			if (counts.Count > 0)
				recent = await AsyncExecuter.ToListAsync(events.OrderByDescending(row => row.OccurredAt)
					.ThenBy(row => row.Id).ThenBy(row => row.Metric).Take(5));
		}
		foreach (var source in sources)
		{
			var total = counts.Where(row => row.Key.Metric == source.Key).Sum(row => row.Value);
			var href = OwnerListHref(source.Key, request);
			totals.Add(new(source.Key, Label(source.Key), total, href));
			foreach (var bucket in buckets)
				periodGroups[bucket.From].Add(new(source.Key, Label(source.Key), counts.GetValueOrDefault((source.Key, PeriodKey(bucket.From, request.GroupBy))),
					OwnerListHref(source.Key, request with { From = bucket.From, To = bucket.To })));
		}
		var result = new StudentAdminDashboardActivityDto
		{
			GeneratedAt = Clock.Now,
			From = request.From, To = request.To, GroupBy = request.GroupBy, Milestones = totals,
			Buckets = buckets.Select(bucket => new StudentAdminDashboardActivityBucketDto(bucket.From, bucket.To, periodGroups[bucket.From])).ToList(),
			Recent = recent.Select(row => Row(row, request.Filter)).ToList()
		};
		if (!staff && input.IncludeConversion && input.Module != "onboarding" && Has(request.Context, "inquiries") && Has(request.Context, "applications"))
		{
			var cohort = await queries.CohortAsync(request.Filter, request.Start, request.End, request.AsOf);
			var values = await AsyncExecuter.FirstOrDefaultAsync(cohort.GroupBy(_ => 1).Select(rows => new
			{
				Inquiries = rows.Count(), Submitted = rows.Count(row => row.Submitted), Finalized = rows.Count(row => row.Finalized)
			}));
			var inquiries = values?.Inquiries ?? 0;
			var submitted = values?.Submitted ?? 0;
			var finalized = values?.Finalized ?? 0;
			result.Conversion = new(inquiries, submitted, finalized,
				inquiries == 0 ? null : Math.Round(100m * finalized / inquiries, 1), request.AsOf);
		}
		if (input.Module != "onboarding" && (input.IncludeWorkflows ?? request.GroupBy != "day") && Has(request.Context, "applications"))
			result.Workflows = await LazyServiceProvider.LazyGetRequiredService<AdmissionPipelineReadService>().GetAdminWorkflowStagesAsync(new AdmissionPipelineListInput
			{
				AcademicYearId = request.Filter.YearId, BoardId = request.Filter.BoardId, MediumId = request.Filter.MediumId,
				StandardId = request.Filter.StandardId, DivisionId = request.Filter.DivisionId
			}, await queries.WorkflowOfferingsAsync(request.Filter), request.Filter, request.AsOf);
		return result;
	}

	public Task<PagedResultDto<StudentAdminDashboardActivityRowDto>> GetMetricAsync(string metric, StudentAdminDashboardActivityInput input) => ReadMetricAsync(metric, input, false);
	public Task<PagedResultDto<StudentAdminDashboardActivityRowDto>> GetStaffMetricAsync(string metric, StudentAdminDashboardActivityInput input) => ReadMetricAsync(metric, input, true);

	private async Task<PagedResultDto<StudentAdminDashboardActivityRowDto>> ReadMetricAsync(string metric, StudentAdminDashboardActivityInput input, bool staff)
	{
		using var read = StudentProfileReadContext.BeginActorRead(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id);
		var request = await AuthorizeAsync(input, staff);
		if (input.SkipCount < 0 || input.MaxResultCount is < 1 or > 100) throw InvalidInput();
		if (metric == "all")
		{
			var all = await queries.MilestonesAsync(request.Filter, request.Context, module: input.Module);
			if (all.Count == 0) throw new AbpAuthorizationException();
			return await ReadPageAsync(MergeEvents(all.Values, request), input, request.Filter);
		}
		var events = await MetricQueryAsync(metric, request);
		return await ReadPageAsync(events, input, request.Filter);
	}

	[Authorize(P.Records_StudentList.View)]
	[Authorize(ShikshaMitraSubModulePermissions.Records)]
	public async Task<StudentPrincipalEnrollmentGrowthDto> GetPrincipalEnrollmentGrowthAsync(StudentAdminDashboardActivityInput input)
	{
		var request = await AuthorizeAsync(input, staff: false);
		if (request.Context.Mode != "principal" || !Has(request.Context, "directory")) throw new AbpAuthorizationException();
		var options = request.Options ?? await dashboard.FiltersAsync(request.Context, request.Filter.YearId);
		return await LazyServiceProvider.LazyGetRequiredService<StudentPrincipalEnrollmentGrowthReader>()
			.ReadAsync(request.Filter, options, request.From, request.To, request.GroupBy,
			Periods(request.From, request.To, request.GroupBy), request.AsOf);
	}

	// Owner list presets reuse the exact metric population before their existing filters and pagination.
	internal async Task<IQueryable<Guid>> GetMetricIdsAsync(string metric, StudentAdminDashboardActivityInput input)
	{
		var request = await AuthorizeAsync(input, staff: null);
		return (await MetricQueryAsync(metric, request)).Select(row => row.Id).Distinct();
	}

	private async Task<IQueryable<ActivityEvent>> MetricQueryAsync(string metric, Request request)
	{
		if (metric is "cohortInquiries" or "cohortSubmitted" or "cohortFinalized")
		{
			if (request.Context.IsCommonStaff || !Has(request.Context, "inquiries") || !Has(request.Context, "applications")) throw new AbpAuthorizationException();
			var cohort = await queries.CohortAsync(request.Filter, request.Start, request.End, request.AsOf);
			if (metric == "cohortSubmitted") cohort = cohort.Where(row => row.Submitted);
			if (metric == "cohortFinalized") cohort = cohort.Where(row => row.Finalized);
			return await queries.InquiryEventsAsync(cohort.Select(row => row.Inquiry), metric);
		}
		if (!StudentAdminDashboardActivityQuery.KnownMilestones.Contains(metric, StringComparer.Ordinal)) throw InvalidInput();
		var sources = await queries.MilestonesAsync(request.Filter, request.Context, metric);
		if (!sources.TryGetValue(metric, out var events)) throw new AbpAuthorizationException();
		return events.Where(row => row.OccurredAt >= request.Start && row.OccurredAt < request.End);
	}

	private async Task<PagedResultDto<StudentAdminDashboardActivityRowDto>> ReadPageAsync(IQueryable<ActivityEvent> events,
		StudentAdminDashboardActivityInput input, StudentModuleDashboardFilter filter)
	{
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToLowerInvariant();
			events = events.Where(row => row.Name.ToLower().Contains(search) || row.Reference.ToLower().Contains(search));
		}
		var total = await AsyncExecuter.CountAsync(events);
		var rows = await AsyncExecuter.ToListAsync(events.OrderByDescending(row => row.OccurredAt).ThenBy(row => row.Id)
			.ThenBy(row => row.Metric).Skip(input.SkipCount).Take(input.MaxResultCount));
		return new(total, rows.Select(row => Row(row, filter)).ToList());
	}

	private static IQueryable<ActivityEvent> MergeEvents(IEnumerable<IQueryable<ActivityEvent>> sources, Request request) =>
		sources.Select(query => query.Where(row => row.OccurredAt >= request.Start && row.OccurredAt < request.End))
			.Aggregate((left, right) => left.Concat(right));

	private async Task<Dictionary<(string Metric, DateOnly Period), int>> GroupAsync(IQueryable<ActivityEvent> events, Request request)
	{
		var offset = (int)AdmissionAssessmentSchedulingService.SchoolTimeZone().BaseUtcOffset.TotalMinutes;
		var monthly = request.GroupBy == "month";
		var grouped = await AsyncExecuter.ToListAsync(events.GroupBy(row => new
		{
			row.Metric,
			row.OccurredAt.AddMinutes(offset).Year,
			row.OccurredAt.AddMinutes(offset).Month,
			Day = monthly ? 1 : row.OccurredAt.AddMinutes(offset).Day
		}).Select(group => new { group.Key.Metric, group.Key.Year, group.Key.Month, group.Key.Day, Count = group.Count() }));
		return grouped.GroupBy(row => (row.Metric, PeriodKey(new DateOnly(row.Year, row.Month, row.Day), request.GroupBy)))
			.ToDictionary(group => group.Key, group => group.Sum(row => row.Count));
	}

	private async Task<Request> AuthorizeAsync(StudentAdminDashboardActivityInput input, bool? staff)
	{
		if (input.AcademicYearId == Guid.Empty) throw InvalidInput();
		if (input.Module is not (null or "all" or "admissions" or "onboarding")) throw InvalidInput();
		await AuthorizationService.CheckAsync(P.Dashboard.View);
		await AuthorizationService.CheckAsync(ShikshaMitraModulePermissions.Students);
		await AuthorizationService.CheckAsync(ShikshaMitraSubModulePermissions.StudentDashboard);
		var context = await dashboard.WorkspaceAsync(input.AcademicYearId, staff);
		if (context.IsCommonStaff && !context.Links.Any(link => link.Id is "inquiries" or "applications" or "onboarding"))
			throw new AbpAuthorizationException();
		var filter = new StudentModuleDashboardFilter(input.AcademicYearId, input.BoardId, input.MediumId, input.StandardId, input.DivisionId);
		var options = filter.HasSelection ? await dashboard.FiltersAsync(context, filter.YearId) : null;
		if (options != null && !filter.Matches(options)) throw InvalidInput();
		var now = Clock.Now.ToUniversalTime();
		var from = input.From ?? input.To ?? AdmissionReportCriteria.LocalDate(now);
		var to = input.To ?? from;
		if (to < from || to.DayNumber - from.DayNumber > 366 || from.Year < 1900 || to.Year == 9999) throw InvalidInput();
		var group = input.GroupBy ?? (from == to ? "day" : "week");
		if (group is not ("day" or "week" or "month")) throw InvalidInput();
		var (start, end) = AdmissionReportCriteria.LocalWindow(new AdmissionReportInput { From = from, To = to });
		return new(context, options, filter,
			from, to, group, start!.Value, end!.Value, now);
	}

	private static List<(DateOnly From, DateOnly To)> Periods(DateOnly from, DateOnly to, string grouping)
	{
		var periods = new List<(DateOnly, DateOnly)>();
		for (var start = from; start <= to;)
		{
			var key = PeriodKey(start, grouping);
			var periodEnd = grouping switch { "month" => key.AddMonths(1).AddDays(-1), "week" => key.AddDays(6), _ => key };
			var end = periodEnd > to ? to : periodEnd;
			periods.Add((start, end));
			start = end.AddDays(1);
		}
		return periods;
	}

	private static DateOnly PeriodKey(DateOnly date, string grouping) => grouping switch
	{
		"month" => new(date.Year, date.Month, 1),
		"week" => date.AddDays(-(((int)date.DayOfWeek + 6) % 7)),
		_ => date
	};

	private static StudentAdminDashboardActivityRowDto Row(ActivityEvent row, StudentModuleDashboardFilter filter) =>
		new(row.Id, row.Metric, row.Name, row.Reference, row.ClassName, row.DivisionName, AdmissionOfferUtcTime.Normalize(row.OccurredAt),
			filter.Link(row.Metric switch
			{
				"setupCompleted" => $"/student/onboarding/setup?case={row.Id:D}",
				"applicationsSubmitted" or "admissionsFinalized" => row.DecisionWorkspace
					? $"/student/admissions/applications?application={row.Id:D}"
					: $"/student/admissions/pipeline?application={row.Id:D}",
				_ => $"/student/admissions/inquiries?inquiryId={row.Id:D}"
			}));

	private static string OwnerListHref(string metric, Request request)
	{
		var path = metric switch
		{
			"setupCompleted" => "/student/onboarding/setup",
			"applicationsSubmitted" or "admissionsFinalized" => "/student/admissions/applications",
			_ => "/student/admissions/inquiries"
		};
		return request.Filter.Link($"{path}?dashboardActivity={metric}&activityFrom={request.From:yyyy-MM-dd}&activityTo={request.To:yyyy-MM-dd}");
	}

	private static readonly Dictionary<string, string> Labels = new(StringComparer.Ordinal)
	{
		["newInquiries"] = "New inquiries",
		["applicationsSubmitted"] = "Applications submitted",
		["admissionsFinalized"] = "Admissions finalized",
		["setupCompleted"] = "Student setup completed"
	};
	private static string Label(string metric) => Labels[metric];
	private static bool Has(StudentModuleDashboardContextDto context, string link) => context.Links.Any(row => row.Id == link);
	private static BusinessException InvalidInput() => new("Students:Admissions:InvalidReport");
	private sealed record Request(StudentModuleDashboardContextDto Context, StudentModuleDashboardFiltersDto? Options, StudentModuleDashboardFilter Filter,
		DateOnly From, DateOnly To, string GroupBy, DateTime Start, DateTime End, DateTime AsOf);
}
