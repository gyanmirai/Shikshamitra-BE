using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Dashboard;

[RemoteService(false)]
public class StudentPrincipalEnrollmentGrowthReader(StudentDirectoryQueryService directory,
	StudentRecordsEnrollmentScopeService enrollmentScope, IUserScopeAccessService userScopes,
	IRepository<AcademicYear, Guid> years) : ApplicationService
{
	internal async Task<StudentPrincipalEnrollmentGrowthDto> ReadAsync(StudentModuleDashboardFilter filter,
		StudentModuleDashboardFiltersDto options, DateOnly from, DateOnly to, string groupBy,
		IReadOnlyList<(DateOnly From, DateOnly To)> periods, DateTime asOf)
	{
		var year = await AsyncExecuter.SingleOrDefaultAsync((await years.GetQueryableAsync())
			.Where(row => row.TenantId == CurrentTenant.Id && row.Id == filter.YearId)
			.Select(row => new { row.StartDate, row.EndDate })) ?? throw new AbpAuthorizationException();
		var schoolToday = AdmissionReportCriteria.LocalDate(asOf);
		var yearStart = DateOnly.FromDateTime(year.StartDate);
		var yearEnd = DateOnly.FromDateTime(year.EndDate);
		var active = await directory.GetPopulationAsync(new StudentDirectoryRequest
		{
			AcademicYearId = filter.YearId, Population = "Active", ActiveEnrollmentOnly = true,
			BoardId = filter.BoardId, MediumId = filter.MediumId, StandardId = filter.StandardId, DivisionId = filter.DivisionId
		});
		var currentActive = await AsyncExecuter.CountAsync(active);
		var eligible = await directory.GetPopulationAsync(new StudentDirectoryRequest
		{
			AcademicYearId = filter.YearId, Population = "All", RequireEnrollment = true
		});
		// Match the owning permanent-record population; exclude pre-activation staging and inaccessible students.
		var scoped = (await enrollmentScope.GetQueryableAsync()).Where(row => row.AcademicYearId == filter.YearId &&
			eligible.Any(student => student.Id == row.StudentId));
		var selected = (await enrollmentScope.FilterHierarchyAsync(scoped, filter.BoardId, filter.MediumId))
			.Where(row => (!filter.StandardId.HasValue || row.StandardId == filter.StandardId) &&
				(!filter.DivisionId.HasValue || row.DivisionId == filter.DivisionId));
		var grouped = await AsyncExecuter.ToListAsync(selected.GroupBy(row => row.AdmissionEffectiveDate)
			.Select(group => new { Date = group.Key, Count = group.Count() }));
		var starts = grouped.Where(group => group.Date.HasValue).Select(group =>
			(Date: DateOnly.FromDateTime(group.Date!.Value), group.Count)).ToList();

		// A narrower current assignment cannot prove a complete historical cohort after students move out of it.
		// Load only the dated history fields from the authorized population, once, for complete year scope.
		var hasHistoricalScope = (await userScopes.GetCurrentUserScopeAsync()).HasAcademicYearWideScope(filter.YearId);
		var history = new List<EnrollmentHistory>();
		if (hasHistoricalScope && from <= schoolToday)
		{
			var rows = await AsyncExecuter.ToListAsync(scoped.Select(row => new { row.AdmissionEffectiveDate, row.AttendancePlacementHistoryJson }));
			history = rows.Select(row => ParseHistory(row.AdmissionEffectiveDate, row.AttendancePlacementHistoryJson)).ToList();
		}
		var selectedStandards = options.Standards.Where(standard =>
			(!filter.MediumId.HasValue || standard.ParentId == filter.MediumId) &&
			(!filter.BoardId.HasValue || options.Mediums.Any(medium => medium.Id == standard.ParentId && medium.ParentId == filter.BoardId)))
			.Select(row => row.Id).ToHashSet();
		var allStandards = options.Standards.Select(row => row.Id).ToHashSet();

		int? Headcount(DateOnly date)
		{
			if (date < yearStart || date > yearEnd || date > schoolToday) return null;
			if (date == schoolToday) return currentActive;
			if (!hasHistoricalScope) return null;
			return HistoricalHeadcount(history, date, filter, selectedStandards, allStandards);
		}

		var points = periods.Select(period =>
		{
			var snapshot = period.To > schoolToday ? schoolToday : period.To;
			return new StudentPrincipalEnrollmentGrowthPointDto(period.From, period.To,
				starts.Where(row => row.Date >= period.From && row.Date <= period.To && row.Date <= schoolToday).Sum(row => row.Count),
				period.From > schoolToday ? null : Headcount(snapshot));
		}).ToList();
		var baseline = Headcount(from.AddDays(-1));
		var latest = from > schoolToday ? null : Headcount(to > schoolToday ? schoolToday : to);
		return new StudentPrincipalEnrollmentGrowthDto
		{
			From = from, To = to, GroupBy = groupBy, GeneratedAt = Clock.Now, Points = points,
			VerifiedEnrollmentCount = starts.Sum(row => row.Count),
			UnknownEnrollmentDates = grouped.Where(row => !row.Date.HasValue).Sum(row => row.Count),
			CurrentActiveStudents = currentActive, NetGrowth = latest.HasValue && baseline.HasValue ? latest.Value - baseline.Value : null,
			HeadcountHistoryComplete = points.All(point => point.ActiveStudents.HasValue),
			Href = filter.Link("/student/records/directory?population=Active", "class-strength")
		};
	}

	private static EnrollmentHistory ParseHistory(DateTime? admissionEffectiveDate, string json)
	{
		var effective = admissionEffectiveDate.HasValue ? DateOnly.FromDateTime(admissionEffectiveDate.Value) : (DateOnly?)null;
		try
		{
			var placements = JsonSerializer.Deserialize<List<AttendanceEnrollmentPlacement>>(json) ?? [];
			return new(effective, placements.OrderBy(placement => placement.Date).ToArray());
		}
		catch (JsonException)
		{
			// A malformed historical record cannot establish either presence or absence.
			return new(effective, null);
		}
	}

	private static int? HistoricalHeadcount(IReadOnlyList<EnrollmentHistory> enrollments, DateOnly date,
		StudentModuleDashboardFilter filter, HashSet<Guid> selectedStandards, HashSet<Guid> allStandards)
	{
		var count = 0;
		foreach (var enrollment in enrollments)
		{
			if (enrollment.Placements == null) return null;
			var placement = enrollment.Placements.LastOrDefault(row => DateOnly.FromDateTime(row.Date) <= date);
			if (placement == null)
			{
				// An official future start excludes this enrollment; an undated earlier state remains unknown.
				if (enrollment.AdmissionEffectiveDate > date) continue;
				return null;
			}
			if (!placement.IsActive) continue;
			if (filter.StandardId.HasValue && filter.StandardId != placement.StandardId ||
				filter.DivisionId.HasValue && filter.DivisionId != placement.DivisionId) continue;
			if (filter.BoardId.HasValue || filter.MediumId.HasValue)
			{
				if (!placement.StandardId.HasValue) continue;
				// Deleted historical hierarchy cannot safely be assigned to a currently selected board or medium.
				if (!allStandards.Contains(placement.StandardId.Value)) return null;
				if (!selectedStandards.Contains(placement.StandardId.Value)) continue;
			}
			count++;
		}
		return count;
	}

	private sealed record EnrollmentHistory(DateOnly? AdmissionEffectiveDate, AttendanceEnrollmentPlacement[]? Placements);
}
