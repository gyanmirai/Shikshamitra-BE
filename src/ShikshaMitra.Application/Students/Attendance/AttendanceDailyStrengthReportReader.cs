using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Students.Attendance;

[RemoteService(false)]
public class AttendanceDailyStrengthReportReader(AttendanceRegisterQueryService register, AttendanceStrengthReportDimensions dimensions) : ITransientDependency
{
	private static readonly string[] Metrics = ["Strength", .. AttendanceStrengthCounts.Columns];

	internal async Task<AttendanceExportData> ReadAsync(AttendanceReportRequest input, bool includeGender)
	{
		var facts = await register.ReadDailyStrengthFactsAsync(input);
		var enhanced = input.Criteria != null;
		var selection = input.Criteria?.Genders ?? [];
		string[] placement = enhanced ? ["Date", "Board", "Medium", "Class", "Division"] : ["Date", "Class", "Division"];
		string[] columns = includeGender ? [.. placement, "Gender", .. Metrics] : [.. placement, .. Metrics];
		if (selection.Length > 0) await dimensions.EnsureGenderVisibleAsync(input.AcademicYearId, []);
		if (facts.Count == 0) return new(columns, [], []);

		var labels = await dimensions.ReadLabelsAsync(facts.Select(fact => fact.DivisionId).Distinct().ToArray());
		var genders = includeGender || selection.Length > 0 ? await dimensions.ReadGendersAsync(facts.Select(fact => fact.StudentId).Distinct().ToArray(), input.AcademicYearId) : null;
		if (selection.Length > 0) facts = facts.Where(fact => AttendanceEnhancedReport.GenderMatches(selection, genders!.GetValueOrDefault(fact.StudentId))).ToList();
		var approved = await dimensions.ReadUnsubmittedLeavesAsync(input.AcademicYearId, input.StartDate, input.EndDate, facts);
		var date = input.StartDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		var rows = new List<object?[]>();
		foreach (var group in facts.GroupBy(fact => fact.StandardId)
			.OrderBy(group => labels[group.First().DivisionId].ClassOrder)
			.ThenBy(group => labels[group.First().DivisionId].ClassName, StringComparer.OrdinalIgnoreCase).ThenBy(group => group.Key))
		{
			var classLabel = labels[group.First().DivisionId];
			AppendRows(rows, date, classLabel, "Class total", group, includeGender ? genders : null, approved, enhanced);
			foreach (var division in group.GroupBy(fact => fact.DivisionId)
				.OrderBy(item => labels[item.Key].DivisionName, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Key))
				AppendRows(rows, date, labels[division.Key], labels[division.Key].DivisionName, division, includeGender ? genders : null, approved, enhanced);
		}
		return new(columns, rows, facts.Select(fact => fact.EnrollmentId).ToArray());
	}

	private static void AppendRows(List<object?[]> result, string date, AttendanceStrengthDivisionLabel label, string division,
		IEnumerable<AttendanceDatedStrengthFact> facts, Dictionary<Guid, string>? genders, HashSet<(Guid Student, DateTime Date)> approved, bool enhanced)
	{
		object?[] placement = enhanced ? [date, label.BoardName, label.MediumName, label.ClassName, division] : [date, label.ClassName, division];
		if (genders == null) result.Add([.. placement, .. Count(facts, approved)]);
		else foreach (var group in facts.GroupBy(fact => genders.GetValueOrDefault(fact.StudentId, AttendanceStrengthReportDimensions.NotRecorded))
			.OrderBy(group => group.Key == AttendanceStrengthReportDimensions.NotRecorded).ThenBy(group => group.Key, StringComparer.Ordinal))
			result.Add([.. placement, enhanced && group.Key == AttendanceStrengthReportDimensions.NotRecorded ? "Not Recorded" : group.Key, .. Count(group, approved)]);
	}

	private static object?[] Count(IEnumerable<AttendanceDatedStrengthFact> facts, HashSet<(Guid Student, DateTime Date)> approved)
	{
		var totals = new AttendanceStrengthCounts();
		foreach (var fact in facts) totals.Add(fact, approved.Contains((fact.StudentId, fact.Date)));
		return [totals.StudentDays, .. totals.Export()];
	}
}
