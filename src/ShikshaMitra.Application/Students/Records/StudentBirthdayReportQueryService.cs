using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
public class StudentBirthdayReportQueryService(StudentBirthdayAppService birthdays) : ApplicationService, ITransientDependency
{
	public const string ReportType = "BirthdayWishList";

	internal async Task<StudentRecordReportPreviewDto> GenerateAsync(StudentRecordReportInput input)
	{
		var scope = ToRosterInput(input);
		var roster = await birthdays.GetReportOccurrencesAsync(scope, null, input.ListFilters);
		var enhanced = input.ListFilters != null;
		var result = new StudentRecordReportPreviewDto
		{
			AsOf = new DateTimeOffset(Clock.Now.ToUniversalTime()),
			Columns = enhanced ? ["Student", "Class", "Division", "Birthday Date", "Day", "Age"] : ["Student", "Class", "Division", "Birthday"],
			Summary = enhanced ? new() { ["Total Birthdays"] = 0, ["Today's Birthdays"] = 0, ["Upcoming Birthdays"] = 0 } : null,
			ExportSubjects = []
		};
		if (roster == null) return result;
		var occurrences = roster.Occurrences;

		result.TotalCount = await AsyncExecuter.LongCountAsync(occurrences);
		if (result.Summary != null)
		{
			var reference = StudentBirthdayOccurrences.DateKey(input.AgeAsOf!.Value);
			result.Summary["Total Birthdays"] = checked((int)result.TotalCount);
			result.Summary["Today's Birthdays"] = await AsyncExecuter.CountAsync(occurrences.Where(row => row.DateKey == reference));
			result.Summary["Upcoming Birthdays"] = await AsyncExecuter.CountAsync(occurrences.Where(row => row.DateKey > reference));
		}
		if (input.SkipCount >= result.TotalCount) return result;

		var rows = await AsyncExecuter.ToListAsync(StudentBirthdayOccurrences.InRosterOrder(occurrences)
			.Skip(input.SkipCount).Take(input.MaxResultCount));
		var ageEligible = await GetAgeEligibleIdsAsync(roster, rows.Select(row => row.StudentId).Distinct().ToArray());
		foreach (var row in rows)
		{
			var birthday = StudentBirthdayOccurrences.FromDateKey(row.DateKey);
			var cells = new Dictionary<string, string?>
			{
				["Student"] = row.StudentName,
				["Class"] = row.StandardName,
				["Division"] = row.DivisionName
			};
			if (enhanced)
			{
				cells["Birthday Date"] = birthday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
				cells["Day"] = birthday.ToString("dddd", CultureInfo.InvariantCulture);
				cells["Age"] = ageEligible.Contains(row.StudentId) ? FormatAge(StudentBirthdayOccurrences.FromDateKey(row.BirthDateKey), input.AgeAsOf!.Value) : null;
			}
			else cells["Birthday"] = birthday.ToString("dd MMM", CultureInfo.InvariantCulture);
			result.Rows.Add(cells);
			result.ExportSubjects.Add(Subject(row, scope.AcademicYearId, enhanced, ageEligible));
		}
		return result;
	}

	internal async Task<List<StudentRecordReportSubject>> GetVisibleSubjectsAsync(StudentRecordReportInput input, Guid[] studentIds)
	{
		var scope = ToRosterInput(input);
		var roster = await birthdays.GetReportOccurrencesAsync(scope, studentIds, input.ListFilters);
		if (roster == null) return [];

		var rows = await AsyncExecuter.ToListAsync(roster.Occurrences);
		var ageEligible = await GetAgeEligibleIdsAsync(roster, studentIds);
		return rows.Select(row => Subject(row, scope.AcademicYearId, input.ListFilters != null, ageEligible)).ToList();
	}

	private async Task<HashSet<Guid>> GetAgeEligibleIdsAsync(StudentBirthdayAppService.BirthdayReportRoster roster, Guid[] ids)
	{
		if (roster.AgeEligibleIds == null || ids.Length == 0) return [];
		return (await AsyncExecuter.ToListAsync(roster.AgeEligibleIds.Where(id => Enumerable.Contains(ids, id)))).ToHashSet();
	}

	private static StudentRecordReportSubject Subject(StudentBirthdayOccurrences.Occurrence row, Guid year, bool enhanced, HashSet<Guid> ageEligible) =>
		new(row.StudentId, year, year, OccurrenceDate: StudentBirthdayOccurrences.FromDateKey(row.DateKey), StandardId: row.StandardId, DivisionId: row.DivisionId)
		{ AgeVisible = enhanced ? ageEligible.Contains(row.StudentId) : null };

	internal static string? FormatAge(DateOnly birth, DateOnly reference)
	{
		if (reference < birth) return null;
		var years = reference.Year - birth.Year;
		if (birth.AddYears(years) > reference) years--;
		var anniversary = birth.AddYears(years);
		var months = Math.Min(11, (reference.Year - anniversary.Year) * 12 + reference.Month - anniversary.Month);
		if (anniversary.AddMonths(months) > reference) months--;
		var days = reference.DayNumber - anniversary.AddMonths(months).DayNumber;
		return FormattableString.Invariant($"{years}y {months}m {days}d");
	}

	private static StudentBirthdayQueryDto ToRosterInput(StudentRecordReportInput input)
	{
		if (input.AcademicYearId is not { } year || input.BirthdayFrom is not { } from || input.BirthdayTo is not { } to ||
			input.StudentId.HasValue || input.Status != null || input.AgeAsOf.HasValue != (input.ListFilters != null) || input.ExitFrom.HasValue || input.ExitTo.HasValue)
			throw new BusinessException(StudentRecordsErrorCodes.InvalidBirthdayQuery);

		return new StudentBirthdayQueryDto
		{
			AcademicYearId = year,
			BoardId = input.ListFilters?.BoardIds == null ? input.BoardId : null,
			MediumId = input.ListFilters?.MediumIds == null ? input.MediumId : null,
			StandardId = input.ListFilters?.StandardIds == null ? input.StandardId : null,
			DivisionId = input.ListFilters?.DivisionIds == null ? input.DivisionId : null,
			Period = "custom",
			StartDate = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
			EndDate = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
			SkipCount = input.SkipCount,
			MaxResultCount = input.MaxResultCount
		};
	}
}
