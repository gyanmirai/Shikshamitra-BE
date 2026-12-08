using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionReportApplicationReader
{
	private static readonly string[] OverviewMetrics =
	[
		"Inquiries", "Applications started", "Applications submitted", "Decisions recorded", "Admissions finalized", "Students activated"
	];

	public async Task<AdmissionReportPreviewDto> ReadOverviewAsync(AdmissionReportInput input)
	{
		var applications = await GetApplicationsAsync(input);
		var setupCases = await GetScopedOnboardingAsync(input.AcademicYearId);
		var scopedSetup = from row in applications
			join setup in setupCases on new { ApplicationId = row.Application.Id, CaseId = row.Application.OnboardingCaseId }
				equals new { setup.ApplicationId, CaseId = (Guid?)setup.Id }
			select new { Case = setup, Application = row };
		var recorded = await GetRecordedDecisionsAsync();
		var activations = await GetActivationsAsync();
		var groupedEvents = new List<List<OverviewCount>>();
		groupedEvents.Add(await CountOverviewEventsAsync(await GetInquiryEventsAsync(input), input));
		groupedEvents.Add(await CountOverviewEventsAsync(applications.Select(row => new OverviewEvent
		{
			HappenedAt = row.Application.CreationTime,
			StandardId = row.StandardId,
			ClassName = row.ClassName,
			Track = row.Track
		}), input));
		groupedEvents.Add(await CountOverviewEventsAsync(applications.Select(row => new OverviewEvent
		{
			HappenedAt = row.FirstSubmittedAt,
			StandardId = row.StandardId,
			ClassName = row.ClassName,
			Track = row.Track
		}), input));
		groupedEvents.Add(await CountOverviewEventsAsync(from row in applications
			join decision in recorded on row.Application.Id equals decision.ApplicationId
			select new OverviewEvent
			{
				HappenedAt = decision.OccurredAt, StandardId = row.StandardId, ClassName = row.ClassName, Track = row.Track
			}, input));
		groupedEvents.Add(await CountOverviewEventsAsync(applications.Select(row => new OverviewEvent
		{
			HappenedAt = row.Application.FinalizedAt,
			StandardId = row.StandardId,
			ClassName = row.ClassName,
			Track = row.Track
		}), input));
		groupedEvents.Add(await CountOverviewEventsAsync(scopedSetup.Select(row => new OverviewEvent
		{
			HappenedAt = activations.Where(item => item.OnboardingCaseId == row.Case.Id).Select(item => (DateTime?)item.CreationTime).Min(),
			StandardId = row.Application.StandardId,
			ClassName = row.Application.ClassName,
			Track = row.Application.Track
		}), input));

		var groups = groupedEvents.SelectMany((items, metric) => items.Select(item => (Metric: metric, Item: item)))
			.GroupBy(row => new { row.Item.Period, row.Item.StandardId, row.Item.ClassName, row.Item.Track })
			.Select(group => new OverviewGroup(group.Key.Period, group.Key.StandardId,
				group.Key.ClassName ?? (group.Key.StandardId.HasValue ? "Class unavailable" : "Unassigned"),
				group.Key.Track, group.ToDictionary(item => item.Metric, item => item.Item.Count)))
			.ToList();
		if (input.Search is { } search)
			groups = groups.Where(group => group.Period.Contains(search, StringComparison.OrdinalIgnoreCase) ||
				group.ClassName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
				TrackLabel(group.Track).Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
		var rows = SortOverview(groups, input.Sorting).Skip(input.SkipCount).Take(input.MaxResultCount).Select(group =>
		{
			var row = new Dictionary<string, string?>
			{
				["Period"] = group.Period,
				["Class"] = group.ClassName,
				["Track"] = TrackLabel(group.Track)
			};
			for (var index = 0; index < OverviewMetrics.Length; index++)
				row[OverviewMetrics[index]] = group.Counts.GetValueOrDefault(index).ToString(CultureInfo.InvariantCulture);
			return row;
		}).ToList();
		var summary = OverviewMetrics.Select((metric, index) => (Metric: metric, Count: groups.Sum(group => group.Counts.GetValueOrDefault(index))))
			.ToDictionary(item => item.Metric, item => item.Count);
		summary["Currently awaiting decision"] = await AsyncExecuter.CountAsync(await PendingDecisionsAsync(applications));
		summary["Currently awaiting finalization"] = await AsyncExecuter.CountAsync(applications.Select(row => row.Application).Where(AwaitingFinalization));
		summary["Currently awaiting activation"] = await AsyncExecuter.CountAsync(scopedSetup.Where(row =>
			row.Case.Status != StudentOnboardingStatus.Cancelled && !row.Case.StudentEnrollmentId.HasValue));
		return new AdmissionReportPreviewDto
		{
			Columns = ["Period", "Class", "Track", .. OverviewMetrics],
			Rows = rows,
			TotalCount = groups.Count,
			Summary = summary
		};
	}

	private static string TrackLabel(AdmissionTrack? track) => track == AdmissionTrack.Rte ? "RTE" : track?.ToString() ?? "Unassigned";

	private static IEnumerable<OverviewGroup> SortOverview(List<OverviewGroup> rows, string? sorting)
	{
		var (column, descending) = SortBy(sorting, "period");
		var metricIndex = Array.FindIndex(OverviewMetrics, metric => SortKey(metric) == column);
		var sorted = column switch
		{
			"class" => descending ? rows.OrderByDescending(row => row.ClassName, StringComparer.OrdinalIgnoreCase)
				: rows.OrderBy(row => row.ClassName, StringComparer.OrdinalIgnoreCase),
			"track" => descending ? rows.OrderByDescending(row => TrackLabel(row.Track), StringComparer.OrdinalIgnoreCase)
				: rows.OrderBy(row => TrackLabel(row.Track), StringComparer.OrdinalIgnoreCase),
			"period" when !descending => rows.OrderBy(row => row.Period, StringComparer.Ordinal),
			_ when metricIndex >= 0 => descending ? rows.OrderByDescending(row => row.Counts.GetValueOrDefault(metricIndex))
				: rows.OrderBy(row => row.Counts.GetValueOrDefault(metricIndex)),
			_ => rows.OrderByDescending(row => row.Period, StringComparer.Ordinal)
		};
		return sorted.ThenByDescending(row => row.Period, StringComparer.Ordinal)
			.ThenBy(row => row.ClassName, StringComparer.OrdinalIgnoreCase)
			.ThenBy(row => row.Track)
			.ThenBy(row => row.StandardId);
	}

	private async Task<IQueryable<OverviewEvent>> GetInquiryEventsAsync(AdmissionReportInput input)
	{
		var inquiries = await _inquiryScope.GetScopedQueryAsync();
		var filteredCycles = await GetCyclesAsync(input);
		var filteredOfferings = FilterOfferings(await GetTenantOfferingsAsync(), input);
		var standards = await GetStandardsAsync();
		var requiresOffering = input.OfferingId.HasValue || input.BoardId.HasValue || input.MediumId.HasValue ||
			input.StandardId.HasValue || input.Track.HasValue;
		return from inquiry in inquiries
			join cycle in filteredCycles on inquiry.AdmissionCycleId equals cycle.Id
			join offering in filteredOfferings on new { CycleId = cycle.Id, OfferingId = inquiry.AdmissionOfferingId }
				equals new { CycleId = offering.AdmissionCycleId, OfferingId = (Guid?)offering.Id } into matchedOfferings
			from offering in matchedOfferings.DefaultIfEmpty()
			where !requiresOffering || offering != null
			join standard in standards on offering.StandardId equals standard.Id into classes
			from standard in classes.DefaultIfEmpty()
			select new OverviewEvent
			{
				HappenedAt = inquiry.CreationTime,
				StandardId = offering == null ? null : offering.StandardId,
				ClassName = standard == null ? null : standard.Name,
				Track = offering == null ? null : offering.Track
			};
	}

	private async Task<List<OverviewCount>> CountOverviewEventsAsync(IQueryable<OverviewEvent> events, AdmissionReportInput input)
	{
		var (start, end) = AdmissionReportCriteria.LocalWindow(input);
		events = events.Where(row => row.HappenedAt.HasValue);
		if (start.HasValue) events = events.Where(row => row.HappenedAt >= start);
		if (end.HasValue) events = events.Where(row => row.HappenedAt < end);
		// The school calendar is Asia/Kolkata, whose UTC offset is fixed for admissions data.
		var offset = (int)AdmissionAssessmentSchedulingService.SchoolTimeZone().BaseUtcOffset.TotalMinutes;
		var daily = input.GroupBy == "day";
		var grouped = from row in events
			let schoolTime = row.HappenedAt!.Value.AddMinutes(offset)
			group row by new
			{
				schoolTime.Year,
				schoolTime.Month,
				Day = daily ? schoolTime.Day : 1,
				row.StandardId,
				row.ClassName,
				row.Track
			}
			into groupRows
			select new
			{
				groupRows.Key.Year, groupRows.Key.Month, groupRows.Key.Day, groupRows.Key.StandardId,
				groupRows.Key.ClassName, groupRows.Key.Track, Count = groupRows.Count()
			};
		var counts = await AsyncExecuter.ToListAsync(grouped);
		return counts.Select(row => new OverviewCount(
			new DateOnly(row.Year, row.Month, row.Day).ToString(daily ? "yyyy-MM-dd" : "yyyy-MM", CultureInfo.InvariantCulture),
			row.StandardId, row.ClassName, row.Track, row.Count)).ToList();
	}

	private sealed class OverviewEvent
	{
		public DateTime? HappenedAt { get; init; }
		public Guid? StandardId { get; init; }
		public string? ClassName { get; init; }
		public AdmissionTrack? Track { get; init; }
	}

	private sealed record OverviewCount(string Period, Guid? StandardId, string? ClassName, AdmissionTrack? Track, int Count);
	private sealed record OverviewGroup(string Period, Guid? StandardId, string ClassName, AdmissionTrack? Track, Dictionary<int, int> Counts);
}
