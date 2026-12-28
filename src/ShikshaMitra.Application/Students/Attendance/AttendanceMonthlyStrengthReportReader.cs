using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Students.Attendance;

[RemoteService(false)]
public class AttendanceMonthlyStrengthReportReader(AttendanceRegisterQueryService register, AttendanceReportService reports,
	AttendanceStrengthReportDimensions dimensions) : ITransientDependency
{
	private static readonly string[] StrengthColumns = ["Month", "Class", "Division", "Opening date", "Opening strength", "Closing date", "Closing strength"];

	internal async Task<AttendanceExportData> ReadAsync(AttendanceReportRequest input, AttendanceReportDefinition definition)
	{
		var enhanced = input.Criteria != null;
		var gendersSelected = input.Criteria?.Genders ?? (input.Gender == null ? [] : [input.Gender]);
		string[] strengthColumns = enhanced ? ["Month", "Board", "Medium", "Class", "Division", "Opening date", "Opening strength", "Closing date", "Closing strength", "Net Change"] : StrengthColumns;
		string[] columns = definition.MonthlyAttendance ? [.. strengthColumns, .. AttendanceStrengthCounts.Columns] : strengthColumns;
		var range = await reports.RangeAsync(input.AcademicYearId, input.StartDate, input.EndDate, definition.SingleMonth);
		var paths = await register.GetExportPathsAsync(input);
		var calendar = await reports.ReadStrengthCalendarAsync(input.AcademicYearId, range.Start, range.End, paths);
		var windows = BuildWindows(paths, calendar);
		if (gendersSelected.Length > 0) await dimensions.EnsureGenderVisibleAsync(input.AcademicYearId, []);
		if (windows.Count == 0) return new(columns, [], []);

		var labels = await dimensions.ReadLabelsAsync(paths.Select(path => path.Division).ToArray());
		var totals = new Dictionary<MonthlyScope, MonthlyStrengthTotals>();
		var subjects = new HashSet<Guid>();
		var firstDay = windows.Values.Min(window => window.FirstOpening);
		var lastDay = windows.Values.Max(window => window.LastClosing);
		await register.ReadStrengthBatchesAsync(input, (firstDay, lastDay), calendar.Contexts, async batch =>
		{
			var applicable = batch.Where(fact => calendar.ApplicableDays[fact.DivisionId].Contains(fact.Date)).ToList();
			subjects.UnionWith(applicable.Select(fact => fact.EnrollmentId));
			if (subjects.Count > 100_000) throw new BusinessException(AttendanceRegisterExportService.TooLarge);
			if (gendersSelected.Length > 0)
			{
				var genders = await dimensions.ReadGendersAsync(applicable.Select(fact => fact.StudentId).Distinct().ToArray(), input.AcademicYearId);
				applicable = applicable.Where(fact => AttendanceEnhancedReport.GenderMatches(gendersSelected, genders.GetValueOrDefault(fact.StudentId))).ToList();
			}
			var approved = definition.MonthlyAttendance
				? await dimensions.ReadUnsubmittedLeavesAsync(input.AcademicYearId, firstDay, lastDay, applicable)
				: [];
			foreach (var fact in applicable)
			{
				var period = StartOfMonth(fact.Date);
				var onLeave = approved.Contains((fact.StudentId, fact.Date));
				var division = new MonthlyScope(period, fact.StandardId, fact.DivisionId);
				var divisionWindow = windows[division];
				var opening = fact.Date == divisionWindow.FirstOpening;
				var closing = fact.Date == divisionWindow.LastClosing;
				Add(division, fact, opening, closing, onLeave);
				Add(new(period, fact.StandardId, null), fact, opening, closing, onLeave);
			}
		});

		var classLabels = labels.Values.GroupBy(label => label.StandardId).ToDictionary(group => group.Key, group => group.First());
		var rows = totals.OrderBy(item => item.Key.Month).ThenBy(item => classLabels[item.Key.Standard].ClassOrder)
			.ThenBy(item => classLabels[item.Key.Standard].ClassName, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Key.Standard)
			.ThenBy(item => item.Key.Division.HasValue)
			.ThenBy(item => item.Key.Division is Guid division ? labels[division].DivisionName : null, StringComparer.OrdinalIgnoreCase)
			.ThenBy(item => item.Key.Division).Select(item =>
			{
				var label = classLabels[item.Key.Standard];
				var division = item.Key.Division is Guid divisionId ? labels[divisionId].DivisionName : "Class total";
				var window = windows[item.Key];
				object?[] placement = enhanced ? [item.Key.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture), label.BoardName, label.MediumName, label.ClassName, division] : [item.Key.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture), label.ClassName, division];
				object?[] row = [.. placement,
					DateLabel(window.FirstOpening, window.LastOpening), item.Value.OpeningStrength,
					DateLabel(window.FirstClosing, window.LastClosing), item.Value.ClosingStrength];
				if (enhanced) row = [.. row, item.Value.ClosingStrength - item.Value.OpeningStrength];
				return definition.MonthlyAttendance ? [.. row, .. item.Value.Attendance.Export()] : row;
			}).ToList();
		return new(columns, rows, subjects.ToArray());

		void Add(MonthlyScope key, AttendanceDatedStrengthFact fact, bool opening, bool closing, bool onLeave)
		{
			if (!totals.TryGetValue(key, out var count)) totals[key] = count = new MonthlyStrengthTotals(!key.Division.HasValue);
			count.AddHeadcounts(fact.StudentId, opening, closing);
			if (definition.MonthlyAttendance) count.Attendance.Add(fact, onLeave);
		}
	}

	private static Dictionary<MonthlyScope, StrengthWindow> BuildWindows(IReadOnlySet<(Guid Standard, Guid Division)> paths,
		AttendanceStrengthCalendar calendar)
	{
		var result = new Dictionary<MonthlyScope, StrengthWindow>();
		foreach (var path in paths)
			foreach (var bucket in calendar.ApplicableDays[path.Division].GroupBy(StartOfMonth))
			{
				var opening = bucket.Min();
				var closing = bucket.Max();
				var window = new StrengthWindow(opening, opening, closing, closing);
				result[new MonthlyScope(bucket.Key, path.Standard, path.Division)] = window;
				var classScope = new MonthlyScope(bucket.Key, path.Standard, null);
				result[classScope] = result.TryGetValue(classScope, out var current)
					? new StrengthWindow(opening < current.FirstOpening ? opening : current.FirstOpening,
						opening > current.LastOpening ? opening : current.LastOpening,
						closing < current.FirstClosing ? closing : current.FirstClosing,
						closing > current.LastClosing ? closing : current.LastClosing)
					: window;
			}
		return result;
	}

	private static DateTime StartOfMonth(DateTime date) => new(date.Year, date.Month, 1);
	private static string DateLabel(DateTime first, DateTime last) => first == last
		? first.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
		: FormattableString.Invariant($"{first:yyyy-MM-dd} to {last:yyyy-MM-dd}");
	private readonly record struct MonthlyScope(DateTime Month, Guid Standard, Guid? Division);
	private readonly record struct StrengthWindow(DateTime FirstOpening, DateTime LastOpening, DateTime FirstClosing, DateTime LastClosing);

	private sealed class MonthlyStrengthTotals(bool classTotal)
	{
		private readonly HashSet<Guid>? openingStudents = classTotal ? [] : null;
		private readonly HashSet<Guid>? closingStudents = classTotal ? [] : null;
		public int OpeningStrength { get; private set; }
		public int ClosingStrength { get; private set; }
		public AttendanceStrengthCounts Attendance { get; } = new();

		public void AddHeadcounts(Guid studentId, bool opening, bool closing)
		{
			if (opening && openingStudents?.Add(studentId) != false) OpeningStrength++;
			if (closing && closingStudents?.Add(studentId) != false) ClosingStrength++;
		}
	}
}
