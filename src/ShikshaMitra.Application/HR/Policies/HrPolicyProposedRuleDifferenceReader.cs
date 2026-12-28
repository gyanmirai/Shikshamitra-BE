using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Policies;

public class HrPolicyProposedRuleDifferenceReader(
	WorkCalendarPolicyReader calendarReader,
	IRepository<PayrollPolicy, Guid> payrollRepository,
	IRepository<AttendancePolicy, Guid> attendanceRepository,
	HrPolicyVersionReadService versions) : ITransientDependency
{
	public async Task<List<string>?> FillAsync(HrPolicyImpactPreviewDto preview, HrPolicyImpactPreviewRequestDto request)
	{
		if (!request.PolicyId.HasValue)
		{
			preview.RuleDifferencesStatus = "new_policy";
			return null;
		}
		object? proposed = preview.PolicyType switch
		{
			"work_calendar" => request.WorkCalendarPolicy,
			"payroll" => request.PayrollPolicy,
			"attendance" => request.AttendancePolicy,
			_ => null
		};
		if (proposed == null)
		{
			proposed = preview.Action switch
			{
				"archive" => new { status = "archived" },
				"set-default" => new { isDefault = true },
				_ => null
			};
		}
		if (proposed == null) return null;
		object? current = preview.PolicyType switch
		{
			"work_calendar" => await calendarReader.GetAsync(request.PolicyId.Value),
			"payroll" => HrPolicyMapping.ToDto(await payrollRepository.GetAsync(request.PolicyId.Value)),
			"attendance" => HrPolicyMapping.ToDto(await attendanceRepository.GetAsync(request.PolicyId.Value)),
			_ => null
		};
		if (current == null) return null;
		preview.RuleDifferences = await versions.CompareProposedRulesAsync(current, proposed);
		preview.RuleDifferencesStatus = "calculated";
		if (preview.Action != "update" || current is not WorkCalendarPolicyDto calendar ||
			proposed is not CreateUpdateWorkCalendarPolicyDto input ||
			calendar.AcademicYearId != input.AcademicYearId || calendar.Name != input.Name?.Trim() ||
			calendar.Status != HrPolicyMapping.MapPolicyStatus(HrPolicyMapping.ParsePolicyStatus(input.Status)) ||
			calendar.EffectiveFrom?.Date != input.EffectiveFrom?.Date || calendar.EffectiveTo?.Date != input.EffectiveTo?.Date ||
			calendar.WeeklyOffPattern != HrPolicyMapping.MapWeeklyOffPattern(HrPolicyMapping.ParseWeeklyOffPattern(input.WeeklyOffPattern)) ||
			calendar.HolidaySyncMode != HrPolicyMapping.MapHolidaySyncMode(HrPolicyMapping.ParseHolidaySyncMode(input.HolidaySyncMode)) ||
			!calendar.CustomWeeklyOffs.ToHashSet().SetEquals(input.CustomWeeklyOffs ?? []))
			return null;

		var (removed, added) = WorkCalendarPolicyChangeDetector.Changes(calendar.Holidays, input.Holidays ?? [], calendar.AcademicYearId);
		var changes = removed.Concat(added).ToList();
		if (changes.Count == 0) return null;
		// A linked override can hide a central holiday in a different month.
		if (calendar.HolidaySyncMode == "linked_with_overrides")
		{
			var links = changes.Where(x => x.CalendarHolidayId.HasValue).Select(x => x.CalendarHolidayId).ToHashSet();
			if (links.Count > 0)
				changes.AddRange((await calendarReader.GetHolidayImportPreviewAsync(calendar.AcademicYearId))
					.Where(x => links.Contains(x.CalendarHolidayId)));
		}

		var months = new HashSet<string>();
		foreach (var row in changes)
		{
			var start = WorkCalendarPolicyChangeDetector.ResolveHolidayFromDate(row);
			var end = WorkCalendarPolicyChangeDetector.ResolveHolidayToDate(row);
			// Fall back to the full policy for invalid or unbounded preview input.
			if (start == default || end < start || end.Year - start.Year > 2) return null;
			var month = new DateOnly(start.Year, start.Month, 1);
			while (true)
			{
				months.Add(month.ToString("yyyy-MM", CultureInfo.InvariantCulture));
				if (month.Year == end.Year && month.Month == end.Month) break;
				month = month.AddMonths(1);
			}
		}
		return months.ToList();
	}
}
